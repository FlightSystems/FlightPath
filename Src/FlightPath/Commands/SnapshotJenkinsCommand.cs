using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using FlightPath.Models;
using FlightPlan;

namespace FlightPath;

internal static class SnapshotJenkinsCommand
{
    internal static void Configure(Command snapshotJenkinsCmd)
    {
        var buildUrlOpt = new Option<string?>(
            name: "--build-url",
            description: "Jenkins BUILD_URL (if omitted, reads env var BUILD_URL)")
        {
            IsRequired = false
        };

        var jobNameOpt = new Option<string?>(
            name: "--job-name",
            description: "Jenkins job name (if omitted, reads env var JOB_NAME)")
        {
            IsRequired = false
        };

        var buildNumberOpt = new Option<string?>(
            name: "--build-number",
            description: "Jenkins build number (if omitted, reads env var BUILD_NUMBER)")
        {
            IsRequired = false
        };

        var deployedAtOpt = new Option<string?>(
            name: "--deployed-at",
            description: "Deployment timestamp (ISO-8601 or unix ms). If omitted, reads env var FLIGHTPLAN_DEPLOYED_AT. If still missing, uses now (UTC).")
        {
            IsRequired = false
        };

        var evidenceCommitOpt = new Option<string?>(
            name: "--evidence-commit",
            description: "Commit SHA for evidence.commit (if omitted, reads env var GIT_COMMIT)")
        {
            IsRequired = false
        };

        var evidenceParametersJsonOpt = new Option<string?>(
            name: "--evidence-parameters-json",
            description: "JSON object string for evidence.parameters (if omitted, reads env var FLIGHTPLAN_EVIDENCE_PARAMETERS_JSON)")
        {
            IsRequired = false
        };

        var environmentIdOpt = new Option<string?>(
            name: "--environment-id",
            description: "Environment id to write into the snapshot (recommended to match your Flight Plan env foreignRef); if omitted, derived from --environment-name")
        {
            IsRequired = false
        };

        var environmentNameOpt = new Option<string?>(
            name: "--environment-name",
            description: "Environment name (if omitted, reads env var FLIGHTPLAN_ENVIRONMENT or DEPLOY_ENVIRONMENT)")
        {
            IsRequired = false
        };

        var sourceOpt = new Option<string>(
            name: "--source",
            getDefaultValue: () => "jenkins",
            description: "Snapshot source label")
        {
            IsRequired = false
        };

        // Services can be provided as:
        // - repeated --service entries: serviceId=version
        // - env var FLIGHTPLAN_SERVICES (comma/newline-separated serviceId=version)
        // - JSON file --services-json-file (array of {serviceId, version})
        // - env var FLIGHTPLAN_SERVICES_JSON (same JSON array)
        var servicesOpt = new Option<List<string>>(
            name: "--service",
            description: "Service deployment entry as serviceId=version (repeatable). If omitted, reads env var FLIGHTPLAN_SERVICES")
        {
            AllowMultipleArgumentsPerToken = true,
            IsRequired = false
        };

        var servicesJsonFileOpt = new Option<FileInfo?>(
            name: "--services-json-file",
            description: "Path to JSON file containing an array of { serviceId, version } objects")
        {
            IsRequired = false
        };

        // deployedTo (destination metadata)
        var deployedToTypeOpt = new Option<string>(
            name: "--deployed-to-type",
            getDefaultValue: () => "jenkins",
            description: "deployedTo.type to emit")
        {
            IsRequired = false
        };

        var deployedToKindOpt = new Option<string?>(
            name: "--deployed-to-kind",
            description: "deployedTo.kind to emit (e.g. cluster, machine, environment)")
        {
            IsRequired = false
        };

        var deployedToIdOpt = new Option<string?>(
            name: "--deployed-to-id",
            description: "deployedTo.id to emit (optional)")
        {
            IsRequired = false
        };

        var deployedToNameOpt = new Option<string?>(
            name: "--deployed-to-name",
            description: "deployedTo.name to emit (optional)")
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

        snapshotJenkinsCmd.AddOption(buildUrlOpt);
        snapshotJenkinsCmd.AddOption(jobNameOpt);
        snapshotJenkinsCmd.AddOption(buildNumberOpt);
        snapshotJenkinsCmd.AddOption(deployedAtOpt);
        snapshotJenkinsCmd.AddOption(evidenceCommitOpt);
        snapshotJenkinsCmd.AddOption(evidenceParametersJsonOpt);
        snapshotJenkinsCmd.AddOption(environmentIdOpt);
        snapshotJenkinsCmd.AddOption(environmentNameOpt);
        snapshotJenkinsCmd.AddOption(sourceOpt);
        snapshotJenkinsCmd.AddOption(servicesOpt);
        snapshotJenkinsCmd.AddOption(servicesJsonFileOpt);
        snapshotJenkinsCmd.AddOption(deployedToTypeOpt);
        snapshotJenkinsCmd.AddOption(deployedToKindOpt);
        snapshotJenkinsCmd.AddOption(deployedToIdOpt);
        snapshotJenkinsCmd.AddOption(deployedToNameOpt);
        snapshotJenkinsCmd.AddOption(outputOpt);
        snapshotJenkinsCmd.AddOption(overwriteOpt);

        snapshotJenkinsCmd.SetHandler(async context =>
        {
            try
            {
                var buildUrl = context.ParseResult.GetValueForOption(buildUrlOpt);
                if (string.IsNullOrWhiteSpace(buildUrl))
                    buildUrl = Environment.GetEnvironmentVariable("BUILD_URL");

                var jobName = context.ParseResult.GetValueForOption(jobNameOpt);
                if (string.IsNullOrWhiteSpace(jobName))
                    jobName = Environment.GetEnvironmentVariable("JOB_NAME");

                var buildNumber = context.ParseResult.GetValueForOption(buildNumberOpt);
                if (string.IsNullOrWhiteSpace(buildNumber))
                    buildNumber = Environment.GetEnvironmentVariable("BUILD_NUMBER");

                var deployedAtRaw = context.ParseResult.GetValueForOption(deployedAtOpt);
                if (string.IsNullOrWhiteSpace(deployedAtRaw))
                    deployedAtRaw = Environment.GetEnvironmentVariable("FLIGHTPLAN_DEPLOYED_AT");

                var evidenceCommit = context.ParseResult.GetValueForOption(evidenceCommitOpt);
                if (string.IsNullOrWhiteSpace(evidenceCommit))
                    evidenceCommit = Environment.GetEnvironmentVariable("GIT_COMMIT");

                var evidenceParametersJson = context.ParseResult.GetValueForOption(evidenceParametersJsonOpt);
                if (string.IsNullOrWhiteSpace(evidenceParametersJson))
                    evidenceParametersJson = Environment.GetEnvironmentVariable("FLIGHTPLAN_EVIDENCE_PARAMETERS_JSON");

                var environmentId = context.ParseResult.GetValueForOption(environmentIdOpt);

                var environmentName = context.ParseResult.GetValueForOption(environmentNameOpt);
                if (string.IsNullOrWhiteSpace(environmentName))
                    environmentName = Environment.GetEnvironmentVariable("FLIGHTPLAN_ENVIRONMENT");
                if (string.IsNullOrWhiteSpace(environmentName))
                    environmentName = Environment.GetEnvironmentVariable("DEPLOY_ENVIRONMENT");

                var source = context.ParseResult.GetValueForOption(sourceOpt) ?? "jenkins";

                var serviceEntries = context.ParseResult.GetValueForOption(servicesOpt) ?? [];
                if (serviceEntries.Count == 0)
                {
                    var fromEnv = Environment.GetEnvironmentVariable("FLIGHTPLAN_SERVICES");
                    if (!string.IsNullOrWhiteSpace(fromEnv))
                    {
                        serviceEntries = fromEnv
                            .Split(new[] { ',', '\n', '\r', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                            .ToList();
                    }
                }

                var servicesJsonFile = context.ParseResult.GetValueForOption(servicesJsonFileOpt);

                                var deployedToType = context.ParseResult.GetValueForOption(deployedToTypeOpt) ?? "jenkins";
                                var deployedToKind = context.ParseResult.GetValueForOption(deployedToKindOpt);
                                var deployedToId = context.ParseResult.GetValueForOption(deployedToIdOpt);
                                var deployedToName = context.ParseResult.GetValueForOption(deployedToNameOpt);

                var output = context.ParseResult.GetValueForOption(outputOpt);
                if (output is null)
					throw new InvalidOperationException("Missing required option: --out");

                var overwrite = context.ParseResult.GetValueForOption(overwriteOpt);

                // Parse services from any source.
                var deployments = new List<(string serviceId, string version)>();

                deployments.AddRange(ParseServiceEntries(serviceEntries));

                if (servicesJsonFile is not null)
                {
                    CliHelpers.EnsureFileExists(servicesJsonFile, "Services JSON file");
                    deployments.AddRange(ParseServicesJson(File.ReadAllText(servicesJsonFile.FullName)));
                }

                var servicesJsonEnv = Environment.GetEnvironmentVariable("FLIGHTPLAN_SERVICES_JSON");
                if (!string.IsNullOrWhiteSpace(servicesJsonEnv))
                    deployments.AddRange(ParseServicesJson(servicesJsonEnv));

                deployments = deployments
                    .Where(d => !string.IsNullOrWhiteSpace(d.serviceId))
                    .Where(d => !string.IsNullOrWhiteSpace(d.version))
                    .DistinctBy(d => (d.serviceId, d.version))
                    .ToList();

                if (deployments.Count == 0)
                    throw new InvalidOperationException("No services provided. Supply one-or-more --service serviceId=version, or set FLIGHTPLAN_SERVICES / FLIGHTPLAN_SERVICES_JSON.");

                if (string.IsNullOrWhiteSpace(environmentId))
                {
                    if (string.IsNullOrWhiteSpace(environmentName))
                        throw new InvalidOperationException("Missing environment. Supply --environment-id, or provide --environment-name / FLIGHTPLAN_ENVIRONMENT / DEPLOY_ENVIRONMENT.");

                    environmentId = $"jenkins://environments/{Uri.EscapeDataString(environmentName!.Trim())}";
                }

                // If the caller didn't explicitly set deployedTo fields, default to environment-based destination.
                if (string.IsNullOrWhiteSpace(deployedToKind))
                    deployedToKind = "environment";

                if (string.IsNullOrWhiteSpace(deployedToName))
                    deployedToName = string.IsNullOrWhiteSpace(environmentName) ? null : environmentName!.Trim();

                if (string.IsNullOrWhiteSpace(deployedToId))
                {
                    deployedToId = string.IsNullOrWhiteSpace(environmentName)
                        ? null
                        : $"jenkins://environments/{Uri.EscapeDataString(environmentName!.Trim())}";
                }

                var deployedAt = ParseDeployedAt(deployedAtRaw);
                if (deployedAt is null)
                    deployedAt = DateTimeOffset.UtcNow;

                var deployedBy = BuildPipelineActor(jobName, buildNumber, buildUrl);

                var evidence = BuildEvidence(buildUrl, jobName, buildNumber, evidenceCommit, evidenceParametersJson);

                var services = new List<DeploymentSnapshotService>();
                foreach (var (serviceId, version) in deployments)
                {
                    services.Add(new DeploymentSnapshotService
                    {
                        ServiceId = serviceId,
                        ServiceKey = serviceId,
                        Description = serviceId,
                        Version = version,
                        DeployedAt = deployedAt,
                        DeployedBy = deployedBy,
                        DeployedTo =
                        [
                            new DeploymentTarget
                            {
                                Type = deployedToType,
                                Kind = deployedToKind,
                                Id = deployedToId,
                                Name = deployedToName
                            }
                        ],
                        Evidence = evidence
                    });
                }

                var snapshot = new DeploymentSnapshot
                {
                    GeneratedAt = DateTimeOffset.UtcNow,
                    Source = source,
                    Environments =
                    [
                        new DeploymentSnapshotEnvironment
                        {
                            EnvironmentId = environmentId!,
                            Description = jobName,
                            Services = services
                        }
                    ]
                };

                var json = JsonSerializer.Serialize(snapshot, CreateSnapshotJsonOptions());

                CliHelpers.WriteOutputTextFile(output, json, overwrite);

                Console.WriteLine($"✔ Deployment snapshot written to {output.FullName}.");
            }
            catch (InvalidOperationException ex)
            {
                Console.Error.WriteLine($"error: {ex.Message}");
                Environment.Exit(1);
            }
            catch (JsonException ex)
            {
                Console.Error.WriteLine($"error: Failed to parse JSON: {ex.Message}");
                Environment.Exit(1);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"error: Failed to generate Jenkins snapshot: {ex.Message}");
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

    private static List<(string serviceId, string version)> ParseServiceEntries(List<string> entries)
    {
        var list = new List<(string serviceId, string version)>();

        foreach (var raw in entries)
        {
            var text = (raw ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(text))
                continue;

            var idx = text.IndexOf('=');
            if (idx <= 0 || idx >= text.Length - 1)
                throw new InvalidOperationException($"Invalid --service entry (expected serviceId=version): {text}");

            var serviceId = text[..idx].Trim();
            var version = text[(idx + 1)..].Trim();

            if (string.IsNullOrWhiteSpace(serviceId) || string.IsNullOrWhiteSpace(version))
                throw new InvalidOperationException($"Invalid --service entry (expected serviceId=version): {text}");

            list.Add((serviceId, version));
        }

        return list;
    }

    private static List<(string serviceId, string version)> ParseServicesJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("services JSON must be an array of { serviceId, version }.");

        var list = new List<(string serviceId, string version)>();
        foreach (var el in doc.RootElement.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object)
                continue;

            var serviceId = el.TryGetProperty("serviceId", out var sidEl) ? sidEl.GetString() : null;
            var version = el.TryGetProperty("version", out var vEl) ? vEl.GetString() : null;

            if (string.IsNullOrWhiteSpace(serviceId) || string.IsNullOrWhiteSpace(version))
                continue;

            list.Add((serviceId.Trim(), version.Trim()));
        }

        return list;
    }

    private static DateTimeOffset? ParseDeployedAt(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var text = raw.Trim();

        // Allow unix ms (common from Jenkins pipeline: currentBuild.startTimeInMillis, etc.)
        if (long.TryParse(text, out var ms) && ms > 0)
            return DateTimeOffset.FromUnixTimeMilliseconds(ms);

        if (DateTimeOffset.TryParse(text, out var dto))
            return dto;

        throw new InvalidOperationException($"Invalid deployed-at value: {raw}. Provide ISO-8601 (e.g. 2026-01-17T12:34:56Z) or unix ms.");
    }

    private static DeploymentSnapshotActor? BuildPipelineActor(string? jobName, string? buildNumber, string? buildUrl)
    {
        jobName = string.IsNullOrWhiteSpace(jobName) ? null : jobName.Trim();
        buildNumber = string.IsNullOrWhiteSpace(buildNumber) ? null : buildNumber.Trim();

        if (jobName is null && buildUrl is null)
            return null;

        var id = !string.IsNullOrWhiteSpace(buildUrl)
            ? buildUrl!.Trim()
            : $"jenkins://jobs/{Uri.EscapeDataString(jobName ?? "unknown")}";

        string? display = null;
        if (jobName is not null && buildNumber is not null)
            display = $"{jobName} #{buildNumber}";
        else if (jobName is not null)
            display = jobName;

        return new DeploymentSnapshotActor
        {
            Type = DeploymentSnapshotActorType.Pipeline,
            Id = id,
            DisplayName = display
        };
    }

    private static DeploymentSnapshotEvidence? BuildEvidence(
        string? buildUrl,
        string? jobName,
        string? buildNumber,
        string? commit,
        string? parametersJson)
    {
        int? buildNumberInt = null;
        if (!string.IsNullOrWhiteSpace(buildNumber) && int.TryParse(buildNumber.Trim(), out var bn))
            buildNumberInt = bn;

        JsonNode? parameters = null;
        if (!string.IsNullOrWhiteSpace(parametersJson))
        {
            parameters = JsonNode.Parse(parametersJson);
            if (parameters is not JsonObject)
                throw new InvalidOperationException("evidence.parameters must be a JSON object.");
        }

        if (string.IsNullOrWhiteSpace(buildUrl)
            && string.IsNullOrWhiteSpace(jobName)
            && buildNumberInt is null
            && string.IsNullOrWhiteSpace(commit)
            && parameters is null)
        {
            return null;
        }

        return new DeploymentSnapshotEvidence
        {
            BuildUrl = string.IsNullOrWhiteSpace(buildUrl) ? null : buildUrl.Trim(),
            JobName = string.IsNullOrWhiteSpace(jobName) ? null : jobName.Trim(),
            BuildNumber = buildNumberInt,
            Commit = string.IsNullOrWhiteSpace(commit) ? null : commit.Trim(),
            Parameters = parameters
        };
    }
}
