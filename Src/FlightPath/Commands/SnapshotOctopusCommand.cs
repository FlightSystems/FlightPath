using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Nodes;
using Octopus.Client;
using Octopus.Client.Exceptions;
using Octopus.Client.Model;
using FlightPath.Models;
using FlightPlan;

namespace FlightPath;

internal static class SnapshotOctopusCommand
{
    internal static void Configure(Command snapshotOctopusCmd)
    {
        var serverOpt = new Option<string>(
            name: "--server",
            description: "Octopus Deploy server URL (e.g. https://octopus.example)")
        {
            IsRequired = true
        };

        var apiKeyOpt = new Option<string?>(
            name: "--apiKey",
            description: "Octopus API key (if omitted, reads env var OCTOPUS_API_KEY)")
        {
            IsRequired = false
        };

        var spaceOpt = new Option<string>(
            name: "--space",
            getDefaultValue: () => "Default",
            description: "Octopus space name")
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

        var projectsOpt = new Option<List<string>>(
            name: "--projects",
            description: "Optional project name(s) or id(s) to include (defaults to all projects)")
        {
            AllowMultipleArgumentsPerToken = true
        };

        var perPackageOpt = new Option<bool>(
            name: "--per-package",
            getDefaultValue: () => true,
            description: "Emit one snapshot service entry per deployed package (recommended); when false, emits one per project")
        {
            IsRequired = false
        };

        var verboseOpt = new Option<bool>(
            name: "--verbose",
            description: "Enable verbose/debug logging")
        {
            IsRequired = false
        };

        var environmentsOpt = new Option<List<string>>(
            name: "--environments",
            description: "Optional environment name(s) or id(s) to include (defaults to all environments)")
        {
            AllowMultipleArgumentsPerToken = true
        };

        snapshotOctopusCmd.AddOption(serverOpt);
        snapshotOctopusCmd.AddOption(apiKeyOpt);
        snapshotOctopusCmd.AddOption(spaceOpt);
        snapshotOctopusCmd.AddOption(outputOpt);
        snapshotOctopusCmd.AddOption(overwriteOpt);
        snapshotOctopusCmd.AddOption(projectsOpt);
        snapshotOctopusCmd.AddOption(environmentsOpt);
        snapshotOctopusCmd.AddOption(perPackageOpt);
        snapshotOctopusCmd.AddOption(verboseOpt);

        snapshotOctopusCmd.SetHandler(context =>
        {
            var server = context.ParseResult.GetValueForOption(serverOpt) ?? string.Empty;
            var apiKey = context.ParseResult.GetValueForOption(apiKeyOpt);
            var space = context.ParseResult.GetValueForOption(spaceOpt) ?? "Default";
            var output = context.ParseResult.GetValueForOption(outputOpt) 
                ?? throw new InvalidOperationException("Missing required option: --out");
            var overwrite = context.ParseResult.GetValueForOption(overwriteOpt);
            var projects = context.ParseResult.GetValueForOption(projectsOpt) ?? [];
            var environments = context.ParseResult.GetValueForOption(environmentsOpt) ?? [];
            var perPackage = context.ParseResult.GetValueForOption(perPackageOpt);
            var verbose = context.ParseResult.GetValueForOption(verboseOpt);

            void Debug(string message)
            {
                if (!verbose)
                    return;

                Console.Error.WriteLine($"[debug] {message}");
            }

            try
            {
                Debug($"Starting Octopus snapshot. server='{server}', space='{space}', perPackage={perPackage}, output='{output.FullName}'");
                if (projects.Count > 0)
                    Debug($"Project filters: {string.Join(", ", projects)}");
                if (environments.Count > 0)
                    Debug($"Environment filters: {string.Join(", ", environments)}");

                var resolvedApiKey = apiKey;
                if (string.IsNullOrWhiteSpace(resolvedApiKey))
                    resolvedApiKey = Environment.GetEnvironmentVariable("OCTOPUS_API_KEY");

                if (string.IsNullOrWhiteSpace(resolvedApiKey))
                {
                    Console.Error.WriteLine("error: Missing Octopus API key. Pass --apiKey or set env var OCTOPUS_API_KEY.");
                    Environment.Exit(1);
                }

                Debug("API key resolved (value not logged).");

                var endpoint = new OctopusServerEndpoint(server, resolvedApiKey);
                var repository = new OctopusRepository(endpoint);

                Debug("Looking up space...");
                var spaceResource = repository.Spaces.FindByName(space);
                if (spaceResource is null)
                {
                    Console.Error.WriteLine($"error: Octopus space not found: {space}");
                    Environment.Exit(1);
                }

                Debug($"Resolved space: id='{spaceResource.Id}', name='{spaceResource.Name}'");

                var spaceRepository = repository.ForSpace(spaceResource);

                Debug("Loading environments...");
                var allEnvironments = spaceRepository.Environments.GetAll();
                var selectedEnvironments = FilterEnvironments(allEnvironments, environments);

                Debug($"Environments: total={allEnvironments.Count}, selected={selectedEnvironments.Count}");

                Debug("Loading projects...");
                var allProjects = spaceRepository.Projects.GetAll().Where(p=>!p.IsDisabled).ToList();
                var selectedProjects = FilterProjects(allProjects, projects);

                Debug($"Projects: total={allProjects.Count}, selected={selectedProjects.Count}");

                var snapshot = new DeploymentSnapshot
                {
                    GeneratedAt = DateTimeOffset.UtcNow,
                    Source = "octopus",
                    Environments = []
                };

                var deploymentCount = 0;
                var serviceCount = 0;

                // Caches to avoid repeated API calls when many services share the same targets.
                var machineNameCache = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

                foreach (var env in selectedEnvironments.OrderBy(e => e.Name))
                {
                    Debug($"Environment '{env.Name}' ({env.Id})...");
                    var snapEnv = new DeploymentSnapshotEnvironment
                    {
                        EnvironmentId = $"octopus://environments/{env.Id}",
                        Description = env.Name,
                        Services = []
                    };

                    foreach (var project in selectedProjects.OrderBy(p => p.Name))
                    {
                        Debug($"  Project '{project.Name}' ({project.Id})...");
                        var latest = GetLatestDeployment(spaceRepository, project.Id, env.Id);
                        if (latest is null)
                        {
                            Debug("    No deployments found.");
                            continue;
                        }

                        deploymentCount++;

                        var release = spaceRepository.Releases.Get(latest.ReleaseId);
                        var deployedAt = latest.Created;

                        var deployedBy = TryCreateDeployedByActor(spaceRepository, latest);

                        var deployedTo = TryCreateDeployedToTargets(spaceRepository, latest, env, machineNameCache);

                        var evidence = BuildEvidence(server, spaceResource.Id, project, env, latest, release);

                        if (perPackage)
                        {
                            // Octopus deployments are driven by the deployment process; derive the set of packages from the
                            // deployment process associated with the deployment/project, then use Release.SelectedPackages to
                            // resolve the effective versions.
                            var deployments = spaceRepository.Releases.GetDeployments(release);
                            var projectServices = new List<DeploymentSnapshotService>();
                            foreach (var d in deployments.Items)
                            {
                                Debug($"    Deployment '{d.Id}' at {d.Created:u}");
                                if (d.EnvironmentId == env.Id)
                                {
                                    var deploymentSnapshot = repository.DeploymentProcesses.Get(d.DeploymentProcessId);
                                    foreach (var step in deploymentSnapshot.Steps)
                                    {
                                        Debug($"      Step: {step.Name} ({step.Id})");
                                        foreach (var action in step.Actions)
                                        {
                                            var packageLabel = step.Name.Replace("Deploy", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
                                            foreach (var pkg in action.Packages)
                                            {
                                                var deployedPackageVersion = release.SelectedPackages?
                                                    .FirstOrDefault(sp =>
                                                        sp.ActionName == action.Name)?
                                                    .Version ?? release.Version;

                                                Debug($"        Package: {pkg.PackageId} ({deployedPackageVersion})");

                                                var svc = new DeploymentSnapshotService
                                                {
                                                    ServiceId = ToPackageServiceId(project.Slug, pkg.PackageId),
                                                    ServiceKey = pkg.PackageId,
                                                    Description = packageLabel,
                                                    Version = deployedPackageVersion,
                                                    DeployedAt = deployedAt,
                                                    DeployedBy = deployedBy,
                                                    DeployedTo = deployedTo,
                                                    Evidence = evidence
                                                };
                                                snapEnv.Services.Add(svc);
                                                projectServices.Add(svc);

                                                serviceCount++;
                                            }
                                        }
                                    }
                                }
                            }
                            if (projectServices.Count == 0)
                            {
                                Debug("    No deployed packages found for this project/environmet.");
                            }
                            if (projectServices.Count == 1)
                            {
                                projectServices.First().Description = project.Name;
                            }
                        }
                        else
                        {
                            snapEnv.Services.Add(new DeploymentSnapshotService
                            {
                                ServiceId = $"octopus://projects/{project.Slug}",
                                ServiceKey = BuildServiceKey(project, packageKey: null),
                                Description = project.Name,
                                Version = release.Version,
                                DeployedAt = deployedAt,
                                DeployedBy = deployedBy,
                                DeployedTo = deployedTo,
                                Evidence = evidence
                            });

                            serviceCount++;
                            continue;
                        }
                    }

                    snapshot.Environments.Add(snapEnv);
                }

                var json = JsonSerializer.Serialize(snapshot, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
                    Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(System.Text.Json.JsonNamingPolicy.CamelCase) }
                });

                CliHelpers.WriteOutputTextFile(output, json, overwrite);
                Debug($"Completed snapshot. deploymentsFound={deploymentCount}, servicesEmitted={serviceCount}");
                Console.WriteLine($"✔ Deployment snapshot written to {output.FullName}.");
            }
            catch (OctopusSecurityException)
            {
                Debug("Octopus authentication failed.");
                Console.Error.WriteLine("error: Octopus authentication failed. Check --apiKey and --server.");
                Environment.Exit(1);
            }
            catch (OctopusResourceNotFoundException ex)
            {
                Debug($"Octopus resource not found: {ex.Message}");
                Console.Error.WriteLine($"error: Octopus resource not found: {ex.Message}");
                Environment.Exit(1);
            }
            catch (Exception ex)
            {
                Debug($"Unhandled error: {ex}");
                Console.Error.WriteLine($"error: Failed to generate Octopus snapshot: {ex.Message}");
                Environment.Exit(1);
            }
        });
    }

    private static string ToPackageServiceId(string projectId, string? packageReferenceName)
    {
        // Keep the identifier stable and URL-safe, but ensure project+package
        // survive any "take last segment" normalization.
        // Example: octopus://services/Projects-12/web

        var safeProject = Uri.EscapeDataString(projectId.Trim());
        var safePackage = string.IsNullOrWhiteSpace(packageReferenceName)
            ? "default"
            : Uri.EscapeDataString(packageReferenceName.Trim());

        return $"octopus://services/{safeProject}/{safePackage}";
    }

    private static string BuildServiceKey(ProjectResource project, string? packageKey)
    {
        var baseKey = project.Slug;
        if (string.IsNullOrWhiteSpace(baseKey))
            baseKey = project.Id;
        baseKey = baseKey.Trim();

        if (!string.IsNullOrWhiteSpace(packageKey))
            return $"{baseKey}:{packageKey.Trim()}";

        return baseKey;
    }

    private static List<DeploymentTarget>? TryCreateDeployedToTargets(
        IOctopusSpaceRepository repository,
        DeploymentResource deployment,
        EnvironmentResource environment,
        Dictionary<string, string?> machineNameCache)
    {
        // Octopus: deployment happens within an environment, but the actual deployment is executed against
        // one or more deployment targets (machines/k8s targets/etc). Best-effort derive target identity.
        try
        {
            // Many Octopus API shapes include one of these properties depending on server/client version.
            var candidates = new[] { "DeployedTo", "DeployedToMachineIds", "MachineIds", "DeploymentTargetIds", "DeploymentTargets" };

            foreach (var propName in candidates)
            {
                var value = GetPropertyValue(deployment, propName);
                var targets = NormalizeTargets(value);
                if (targets.Count == 0)
                    continue;

                var deployedTo = new List<DeploymentTarget>();
                foreach (var t in targets)
                {
                    // Prefer mapping known Octopus id prefixes to more meaningful kinds.
                    // Examples: Machines-123 -> kind=machine, KubernetesClusters-5 -> kind=cluster
                    var (kind, idUrl) = TryMapOctopusTargetId(t);

                    // If we can't map it to a known/usable Octopus target id, skip it.
                    // This avoids accidentally treating unrelated strings (e.g., environment names)
                    // as deployment targets.
                    if (string.IsNullOrWhiteSpace(idUrl))
                        continue;

                    string? displayName = null;
                    if (string.Equals(kind, "machine", StringComparison.OrdinalIgnoreCase) && LooksLikeOctopusId(t))
                        displayName = TryResolveMachineName(repository, t.Trim(), machineNameCache);

                    deployedTo.Add(new DeploymentTarget
                    {
                        Type = "octopus",
                        Kind = kind,
                        Id = idUrl,
                        // Always prefer a meaningful name; fall back to the raw token if we can't resolve it.
                        Name = !string.IsNullOrWhiteSpace(displayName) ? displayName : t
                    });
                }

                // If we didn't manage to derive any real targets from this property, keep looking.
                if (deployedTo.Count == 0)
                    continue;

                return deployedTo;
            }

            // If no target info is available, omit deployedTo rather than lying.
            return null;
        }
        catch
        {
            return null;
        }
    }

    private static DeploymentSnapshotActor? TryCreateDeployedByActor(IOctopusSpaceRepository repository, DeploymentResource deployment)
    {
        var deployedByName = deployment.DeployedBy;
        var deployedById = deployment.DeployedById;

        if (string.IsNullOrWhiteSpace(deployedByName) && string.IsNullOrWhiteSpace(deployedById))
            return null;

        var isSystem = LooksLikeSystemActor(deployedByName);
        var actorType = isSystem ? DeploymentSnapshotActorType.System : DeploymentSnapshotActorType.User;

        var actorId = ToOctopusActorId(actorType, deployedById, deployedByName);
        if (string.IsNullOrWhiteSpace(actorId))
            return null;

        return new DeploymentSnapshotActor
        {
            Type = actorType,
            Id = actorId,
            DisplayName = string.IsNullOrWhiteSpace(deployedByName) ? null : deployedByName
        };
    }

    private static bool LooksLikeSystemActor(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;

        var n = name.Trim();
        return n.Equals("system", StringComparison.OrdinalIgnoreCase) ||
               n.Equals("octopus server", StringComparison.OrdinalIgnoreCase) ||
               n.Equals("octopusdeploy", StringComparison.OrdinalIgnoreCase) ||
               n.Contains("octopus server", StringComparison.OrdinalIgnoreCase);
    }

    private static string? ToOctopusActorId(DeploymentSnapshotActorType type, string? rawId, string? name)
    {
        // Prefer stable Octopus IDs when available; otherwise fall back to a slug-based name identifier.
        if (!string.IsNullOrWhiteSpace(rawId))
        {
            var trimmed = rawId.Trim();
            if (trimmed.Contains("://", StringComparison.Ordinal))
                return trimmed;

            // Common Octopus user id shapes: Users-123 (or users-123)
            var dash = trimmed.LastIndexOf('-');
            var prefix = dash > 0 ? trimmed[..dash] : trimmed;
            if (prefix.Equals("Users", StringComparison.OrdinalIgnoreCase) || prefix.Equals("users", StringComparison.OrdinalIgnoreCase))
                return $"octopus://users/{trimmed}";

            // Unknown actor id shape; keep it opaque but still namespaced.
            return $"octopus://actors/{trimmed}";
        }

        if (type == DeploymentSnapshotActorType.System)
            return "octopus://system/octopus";

        var slug = Slugify(name);
        if (string.IsNullOrWhiteSpace(slug))
            return null;

        return $"octopus://users/name/{slug}";
    }

    private static string Slugify(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var sb = new System.Text.StringBuilder(value.Length);
        var prevDash = false;
        foreach (var ch in value)
        {
            var lower = char.ToLowerInvariant(ch);

            var ok =
                (lower >= 'a' && lower <= 'z') ||
                (lower >= '0' && lower <= '9');

            if (ok)
            {
                sb.Append(lower);
                prevDash = false;
                continue;
            }

            if (!prevDash)
            {
                sb.Append('-');
                prevDash = true;
            }
        }

        return sb.ToString().Trim('-');
    }

    private static (string? kind, string? idUrl) TryMapOctopusTargetId(string value)
    {
        if (!LooksLikeOctopusId(value))
            return (null, null);

        var v = value.Trim();
        var dash = v.LastIndexOf('-');
        var prefix = dash > 0 ? v[..dash] : v;

        // Keep URL segments stable + human readable. These are descriptive; matching logic treats ids as opaque.
        return prefix switch
        {
            "Machines" => ("machine", $"octopus://machines/{v}"),
            "KubernetesClusters" => ("cluster", $"octopus://kubernetesClusters/{v}"),
            // Keep the id, but omit kind if we can't confidently translate to a useful destination category.
            "DeploymentTargets" => (null, $"octopus://deploymentTargets/{v}"),
            _ => (null, $"octopus://targets/{v}")
        };
    }

    private static string? TryResolveMachineName(
        IOctopusSpaceRepository repository,
        string machineId,
        Dictionary<string, string?> cache)
    {
        if (string.IsNullOrWhiteSpace(machineId))
            return null;

        if (cache.TryGetValue(machineId, out var cached))
            return cached;

        string? name = null;
        try
        {
            var machine = repository.Machines.Get(machineId);
            name = machine?.Name;
        }
        catch
        {
            // best-effort only
        }

        cache[machineId] = name;
        return name;
    }

    private static object? GetPropertyValue(object obj, string propertyName)
    {
        var t = obj.GetType();
        var p = t.GetProperty(propertyName);
        return p?.GetValue(obj);
    }

    private static List<string> NormalizeTargets(object? value)
    {
        var targets = new List<string>();
        if (value is null)
            return targets;

        if (value is string s)
        {
            if (!string.IsNullOrWhiteSpace(s))
            {
                // Some Octopus shapes return a single string that may contain multiple targets.
                // Split on common separators.
                var parts = s.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                foreach (var part in parts)
                {
                    if (!string.IsNullOrWhiteSpace(part))
                        targets.Add(part.Trim());
                }
            }
            return targets;
        }

        if (value is IEnumerable<string> ss)
        {
            foreach (var x in ss)
            {
                if (string.IsNullOrWhiteSpace(x))
                    continue;

                var parts = x.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                foreach (var part in parts)
                {
                    if (!string.IsNullOrWhiteSpace(part))
                        targets.Add(part.Trim());
                }
            }
            return targets;
        }

        // Some shapes might return IEnumerable<object> / arrays; ToString() is best-effort.
        if (value is System.Collections.IEnumerable any)
        {
            foreach (var x in any)
            {
                var text = x?.ToString();
                if (!string.IsNullOrWhiteSpace(text))
                    targets.Add(text.Trim());
            }
        }

        return targets;
    }

    private static bool LooksLikeOctopusId(string value)
    {
        // Very loose: Machines-123, DeploymentTargets-1, etc.
        if (string.IsNullOrWhiteSpace(value)) return false;
        var v = value.Trim();
        var dash = v.LastIndexOf('-');
        if (dash <= 0 || dash == v.Length - 1) return false;
        return int.TryParse(v[(dash + 1)..], out _);
    }

    private static DeploymentResource? GetLatestDeployment(IOctopusSpaceRepository repository, string projectId, string environmentId)
    {

        // 3. Query deployments filtered by project + environment
        var deployments = repository.Deployments.FindBy([projectId], [environmentId]);

        // 4. Get the most recent deployment
        var latestDeployment = deployments.Items
            .OrderByDescending(d => d.Created)
            .FirstOrDefault();

        return latestDeployment;
    }

    private static DeploymentSnapshotEvidence? BuildEvidence(
        string server,
        string spaceId,
        ProjectResource project,
        EnvironmentResource environment,
        DeploymentResource deployment,
        ReleaseResource release)
    {
        static string? TryExtractLastPathSegment(string? link)
        {
            if (string.IsNullOrWhiteSpace(link))
                return null;

            var trimmed = link.Trim();

            // Remove query string if present.
            var q = trimmed.IndexOf('?', StringComparison.Ordinal);
            if (q >= 0)
                trimmed = trimmed[..q];

            trimmed = trimmed.TrimEnd('/');
            if (trimmed.Length == 0)
                return null;

            var lastSlash = trimmed.LastIndexOf('/');
            return lastSlash >= 0 ? trimmed[(lastSlash + 1)..] : trimmed;
        }

        string? projectDeploymentProcessSnapshotLink = null;
        if (release.Links is not null && release.Links.TryGetValue("ProjectDeploymentProcessSnapshot", out var pdps) && !string.IsNullOrWhiteSpace(pdps))
            projectDeploymentProcessSnapshotLink = pdps;

        var parameters = new JsonObject
        {
            ["spaceId"] = spaceId,
            ["projectId"] = project.Id,
            ["projectName"] = project.Name,
            ["environmentId"] = environment.Id,
            ["environmentName"] = environment.Name,
            ["deploymentId"] = deployment.Id,
            ["releaseId"] = deployment.ReleaseId,
            ["releaseVersion"] = release.Version,
            ["taskId"] = string.IsNullOrWhiteSpace(deployment.TaskId) ? null : deployment.TaskId,
            ["projectDeploymentProcessSnapshotId"] = TryExtractLastPathSegment(projectDeploymentProcessSnapshotLink)
        };

        string? buildUrl = null;
        if (!string.IsNullOrWhiteSpace(deployment.TaskId))
        {
            var baseUrl = (server ?? string.Empty).TrimEnd('/');
            if (!string.IsNullOrWhiteSpace(baseUrl))
                buildUrl = $"{baseUrl}/app#/tasks/{deployment.TaskId}";
        }

        return new DeploymentSnapshotEvidence
        {
            BuildUrl = buildUrl,
            Parameters = parameters
        };
    }

    private static List<EnvironmentResource> FilterEnvironments(List<EnvironmentResource> environments, List<string> filters)
    {
        if (filters is null || filters.Count == 0)
            return environments;

        var filterSet = new HashSet<string>(filters.Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f.Trim()), StringComparer.OrdinalIgnoreCase);
        return [.. environments.Where(e => filterSet.Contains(e.Id) || filterSet.Contains(e.Name))];
    }

    private static List<ProjectResource> FilterProjects(List<ProjectResource> projects, List<string> filters)
    {
        if (filters is null || filters.Count == 0)
            return projects;

        var filterSet = new HashSet<string>(filters.Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f.Trim()), StringComparer.OrdinalIgnoreCase);
        return [.. projects.Where(p => filterSet.Contains(p.Id) || filterSet.Contains(p.Name))];
    }
}
