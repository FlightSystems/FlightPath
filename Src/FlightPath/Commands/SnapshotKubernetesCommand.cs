using System.CommandLine;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using FlightPath.Models;
using FlightPlan;

namespace FlightPath;

internal static class SnapshotKubernetesCommand
{
    internal static void Configure(Command snapshotKubernetesCmd)
    {
        var environmentIdOpt = new Option<string?>(
            name: "--environment-id",
            description: "Environment id to write into the snapshot (defaults to kubernetes://<context>/<namespace>)")
        {
            IsRequired = false
        };

        var sourceOpt = new Option<string>(
            name: "--source",
            getDefaultValue: () => "kubernetes",
            description: "Snapshot source label")
        {
            IsRequired = false
        };

        var kubeconfigOpt = new Option<FileInfo?>(
            name: "--kubeconfig",
            description: "Path to kubeconfig file (passed to kubectl)")
        {
            IsRequired = false
        };

        var contextOpt = new Option<string?>(
            name: "--context",
            description: "Kubernetes context name (passed to kubectl)")
        {
            IsRequired = false
        };

        var namespaceOpt = new Option<string>(
            name: "--namespace",
            getDefaultValue: () => "default",
            description: "Namespace to snapshot (ignored if --all-namespaces)")
        {
            IsRequired = false
        };

        var allNamespacesOpt = new Option<bool>(
            name: "--all-namespaces",
            description: "Snapshot workloads across all namespaces")
        {
            IsRequired = false
        };

        var timeoutSecondsOpt = new Option<int>(
            name: "--timeout-seconds",
            getDefaultValue: () => 20,
            description: "Timeout (seconds) for kubectl commands")
        {
            IsRequired = false
        };

        var outputOpt = new Option<FileInfo>(
            aliases: ["-o", "--out"],
            description: "Output snapshot JSON file")
        {
            IsRequired = true
        };

        var overwriteOpt = new Option<bool>(
            name: "--overwrite",
            description: "Overwrite the output file if it already exists")
        {
            IsRequired = false
        };

        snapshotKubernetesCmd.AddOption(environmentIdOpt);
        snapshotKubernetesCmd.AddOption(sourceOpt);
        snapshotKubernetesCmd.AddOption(kubeconfigOpt);
        snapshotKubernetesCmd.AddOption(contextOpt);
        snapshotKubernetesCmd.AddOption(namespaceOpt);
        snapshotKubernetesCmd.AddOption(allNamespacesOpt);
        snapshotKubernetesCmd.AddOption(timeoutSecondsOpt);
        snapshotKubernetesCmd.AddOption(outputOpt);
        snapshotKubernetesCmd.AddOption(overwriteOpt);

        snapshotKubernetesCmd.SetHandler(context =>
        {
            try
            {
                var environmentId = context.ParseResult.GetValueForOption(environmentIdOpt);
                var source = context.ParseResult.GetValueForOption(sourceOpt) ?? "kubernetes";
                var kubeconfig = context.ParseResult.GetValueForOption(kubeconfigOpt);
                var kubeContext = context.ParseResult.GetValueForOption(contextOpt);
                var @namespace = context.ParseResult.GetValueForOption(namespaceOpt) ?? "default";
                var allNamespaces = context.ParseResult.GetValueForOption(allNamespacesOpt);
                var timeoutSeconds = context.ParseResult.GetValueForOption(timeoutSecondsOpt);
                var output = context.ParseResult.GetValueForOption(outputOpt);
                if (output is null)
                    throw new InvalidOperationException("Missing required option: --out");
                var overwrite = context.ParseResult.GetValueForOption(overwriteOpt);

                if (timeoutSeconds < 1)
                    timeoutSeconds = 1;

                var now = DateTimeOffset.UtcNow;

                var ctx = kubeContext;
                if (string.IsNullOrWhiteSpace(ctx))
                {
                    ctx = TryGetCurrentContext(kubeconfig, timeoutSeconds);
                }

                var baseEnvId = environmentId;
                if (string.IsNullOrWhiteSpace(baseEnvId))
                {
                    var nsPart = allNamespaces ? "_all" : @namespace;
                    baseEnvId = $"kubernetes://{(string.IsNullOrWhiteSpace(ctx) ? "current" : ctx)}/{nsPart}";
                }

                var workloadsJson = GetWorkloadsJson(kubeconfig, ctx, @namespace, allNamespaces, timeoutSeconds);

                var byNamespace = ParseWorkloads(workloadsJson, cluster: ctx);

                var environments = new List<DeploymentSnapshotEnvironment>();

                if (allNamespaces)
                {
                    foreach (var kvp in byNamespace.OrderBy(k => k.Key, StringComparer.Ordinal))
                    {
                        var envId = environmentId;
                        if (string.IsNullOrWhiteSpace(envId))
                            envId = $"kubernetes://{(string.IsNullOrWhiteSpace(ctx) ? "current" : ctx)}/{kvp.Key}";

                        environments.Add(new DeploymentSnapshotEnvironment
                        {
                            EnvironmentId = envId!,
                            Description = string.IsNullOrWhiteSpace(ctx) ? kvp.Key : $"{ctx}/{kvp.Key}",
                            Services = kvp.Value
                        });
                    }
                }
                else
                {
                    byNamespace.TryGetValue(@namespace, out var services);
                    services ??= [];

                    environments.Add(new DeploymentSnapshotEnvironment
                    {
                        EnvironmentId = baseEnvId!,
                        Description = string.IsNullOrWhiteSpace(ctx) ? @namespace : $"{ctx}/{@namespace}",
                        Services = services
                    });
                }

                if (environments.Count == 0)
                {
                    Console.Error.WriteLine("error: No Kubernetes workloads found.");
                    Environment.Exit(1);
                }

                var snapshot = new DeploymentSnapshot
                {
                    GeneratedAt = now,
                    Source = source,
                    Environments = environments
                };

                var json = JsonSerializer.Serialize(snapshot, CreateSnapshotJsonOptions());

                CliHelpers.WriteOutputTextFile(output, json, overwrite);

                Console.WriteLine($"✔ Deployment snapshot written to {output.FullName}.");
            }
            catch (JsonException ex)
            {
                Console.Error.WriteLine($"error: Failed to parse kubectl JSON output: {ex.Message}");
                Environment.Exit(1);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"error: Failed to generate Kubernetes snapshot: {ex.Message}");
                Environment.Exit(1);
            }
        });
    }

    private static JsonSerializerOptions CreateSnapshotJsonOptions()
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }

    private static string? TryGetCurrentContext(FileInfo? kubeconfig, int timeoutSeconds)
    {
        try
        {
            var args = new List<string> { "config", "current-context" };
            var result = RunKubectl(kubeconfig, context: null, args, timeoutSeconds);
            return string.IsNullOrWhiteSpace(result) ? null : result.Trim();
        }
        catch
        {
            return null;
        }
    }

    private static string GetWorkloadsJson(FileInfo? kubeconfig, string? context, string @namespace, bool allNamespaces, int timeoutSeconds)
    {
        // Workload kinds that commonly represent "deployed services" (things that run pods).
        // NOTE: CronJobs require special parsing for jobTemplate.
        var resources = "deploy,sts,ds,job,cronjob,pod";

        var args = new List<string> { "get", resources };
        if (allNamespaces)
            args.AddRange(["-A"]);
        else
            args.AddRange(["-n", @namespace]);

        args.AddRange(["-o", "json"]);

        return RunKubectl(kubeconfig, context, args, timeoutSeconds);
    }

    private static Dictionary<string, List<DeploymentSnapshotService>> ParseWorkloads(string kubectlJson, string? cluster)
    {
        using var doc = JsonDocument.Parse(kubectlJson);
        var root = doc.RootElement;

        if (!root.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            return new Dictionary<string, List<DeploymentSnapshotService>>(StringComparer.Ordinal);

        var byNamespace = new Dictionary<string, List<DeploymentSnapshotService>>(StringComparer.Ordinal);

        foreach (var item in items.EnumerateArray())
        {
            var kind = item.TryGetProperty("kind", out var kindEl) ? kindEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(kind))
                continue;

            var apiVersion = item.TryGetProperty("apiVersion", out var apiEl) ? apiEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(apiVersion))
                apiVersion = "v1";

            if (!item.TryGetProperty("metadata", out var metadata))
                continue;

            var name = metadata.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(name))
                continue;

            var ns = metadata.TryGetProperty("namespace", out var nsEl) ? nsEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(ns))
                ns = "default";

            var images = ExtractContainerImages(item, kind);
            if (images.Count == 0)
                continue;

            var version = images.Count == 1
                ? ExtractImageVersion(images[0])
                : string.Join(",", images.Select(ExtractImageVersion));

            // Encode kind into the URL. Including apiVersion makes ids unambiguous across groups.
            // Example: kubernetes://apps/v1/deployment/default/api
            var serviceId = $"kubernetes://{apiVersion}/{kind.ToLowerInvariant()}/{ns}/{name}";

            // A stable, generator-provided key for naming services when reverse-engineering.
            // Keep it human-ish and consistent across snapshots.
            var key = $"{apiVersion}/{kind.ToLowerInvariant()}/{ns}/{name}";
            var serviceKey = string.IsNullOrWhiteSpace(cluster) ? key : $"{cluster}:{key}";

            var svc = new DeploymentSnapshotService
            {
                ServiceId = serviceId,
                ServiceKey = serviceKey,
                Description = $"{kind} {ns}/{name}",
                Version = string.IsNullOrWhiteSpace(version) ? "unknown" : version,
                DeployedAt = null,
                DeployedBy = null,
                DeployedTo =
                [
                    new DeploymentTarget
                    {
                        Type = "kubernetes",
                        Kind = "cluster",
                        Id = $"kubernetes://clusters/{(string.IsNullOrWhiteSpace(cluster) ? "current" : cluster)}/namespaces/{ns}",
                        Name = string.IsNullOrWhiteSpace(cluster) ? null : cluster,
                        Cluster = cluster,
                        Namespace = ns,
                    }
                ]
            };

            if (!byNamespace.TryGetValue(ns, out var list))
            {
                list = [];
                byNamespace[ns] = list;
            }

            list.Add(svc);
        }

        foreach (var kvp in byNamespace)
        {
            kvp.Value.Sort((a, b) => string.Compare(a.ServiceId, b.ServiceId, StringComparison.Ordinal));
        }

        return byNamespace;
    }

    private static List<string> ExtractContainerImages(JsonElement workload, string kind)
    {
        // Most workload kinds: spec.template.spec.containers[].image
        // CronJob: spec.jobTemplate.spec.template.spec.containers[].image
        if (!TryGetPodSpec(workload, kind, out var podSpec))
            return [];

        if (!podSpec.TryGetProperty("containers", out var containers) || containers.ValueKind != JsonValueKind.Array)
            return [];

        var images = new List<string>();
        foreach (var c in containers.EnumerateArray())
        {
            if (c.TryGetProperty("image", out var imgEl))
            {
                var img = imgEl.GetString();
                if (!string.IsNullOrWhiteSpace(img))
                    images.Add(img);
            }
        }

        return images;
    }

    private static bool TryGetPodSpec(JsonElement workload, string kind, out JsonElement podSpec)
    {
        podSpec = default;

        if (!workload.TryGetProperty("spec", out var spec))
            return false;

        // Pod
        if (string.Equals(kind, "Pod", StringComparison.OrdinalIgnoreCase))
        {
            podSpec = spec;
            return true;
        }

        // CronJob
        if (string.Equals(kind, "CronJob", StringComparison.OrdinalIgnoreCase))
        {
            if (!spec.TryGetProperty("jobTemplate", out var jobTemplate))
                return false;
            if (!jobTemplate.TryGetProperty("spec", out var jobSpec))
                return false;
            if (!jobSpec.TryGetProperty("template", out var template))
                return false;
            if (!template.TryGetProperty("spec", out podSpec))
                return false;
            return true;
        }

        // Default: spec.template.spec
        if (!spec.TryGetProperty("template", out var t))
            return false;
        if (!t.TryGetProperty("spec", out podSpec))
            return false;
        return true;
    }

    private static string ExtractImageVersion(string image)
    {
        var img = (image ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(img))
            return "unknown";

        var at = img.LastIndexOf('@');
        if (at >= 0 && at < img.Length - 1)
            return img[(at + 1)..];

        // Tag is the last ':' after the last '/'
        var lastSlash = img.LastIndexOf('/');
        var lastColon = img.LastIndexOf(':');
        if (lastColon > lastSlash && lastColon < img.Length - 1)
            return img[(lastColon + 1)..];

        return "latest";
    }

    private static string RunKubectl(FileInfo? kubeconfig, string? context, List<string> args, int timeoutSeconds)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "kubectl",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };

        if (kubeconfig is not null)
        {
            startInfo.ArgumentList.Add("--kubeconfig");
            startInfo.ArgumentList.Add(kubeconfig.FullName);
        }

        if (!string.IsNullOrWhiteSpace(context))
        {
            startInfo.ArgumentList.Add("--context");
            startInfo.ArgumentList.Add(context);
        }

        foreach (var a in args)
            startInfo.ArgumentList.Add(a);

        using var proc = new Process { StartInfo = startInfo };

        try
        {
            proc.Start();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Failed to start kubectl. Is it installed and on PATH? {ex.Message}");
        }

        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();

        if (!proc.WaitForExit(timeoutSeconds * 1000))
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
            throw new TimeoutException($"kubectl timed out after {timeoutSeconds}s.");
        }

        if (proc.ExitCode != 0)
        {
            var msg = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
            throw new InvalidOperationException($"kubectl failed (exit {proc.ExitCode}). Output: {msg}".Trim());
        }

        if (string.IsNullOrWhiteSpace(stdout))
            throw new InvalidOperationException("kubectl returned no output.");

        // Some kubectl commands add trailing newlines; trim only ends.
        return stdout.Trim();
    }
}
