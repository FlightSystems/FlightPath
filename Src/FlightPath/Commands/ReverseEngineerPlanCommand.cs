using System.CommandLine;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FlightPath.Models;
using FlightPlan;

namespace FlightPath;

internal static class ReverseEngineerPlanCommand
{
    private const string EmbeddedBaseDataclassesResourceName = "FlightPlan.Cli.Embedded.base-dataclasses.yaml";
    private const string EmbeddedBasePlatformsResourceName = "FlightPlan.Cli.Embedded.base-platforms.yaml";
    private const string EmbeddedOrgTeamsResourceName = "FlightPlan.Cli.Embedded.org-teams.yaml";
    private const string EmbeddedOrgZonesResourceName = "FlightPlan.Cli.Embedded.org-zones.yaml";
    private const string EmbeddedOrgEnvironmentsResourceName = "FlightPlan.Cli.Embedded.org-environments.yaml";

    internal static void Configure(Command reverseEngineerPlanCmd)
    {
        var snapshotArg = new Argument<FileInfo>(
            name: "snapshot",
            description: "Deployment snapshot JSON file");

        var outputOpt = new Option<FileInfo?>(
            aliases: ["-o", "--out"],
            description: "Output flightplan.yaml file (defaults to stdout if omitted)");

        var outDirOpt = new Option<DirectoryInfo?>(
            name: "--out-dir",
            description: "Output directory to write flightplan.yaml plus supporting registry files (publish-ready folder)")
        {
            IsRequired = false
        };

        var overwriteOpt = new Option<bool>(
            name: "--overwrite",
            description: "Overwrite the output file if it already exists")
        {
            IsRequired = false
        };

        var nameOpt = new Option<string?>(
            name: "--name",
            description: "Application name to write into the generated flightplan.yaml");

        var descriptionOpt = new Option<string?>(
            name: "--description",
            description: "Application description to write into the generated flightplan.yaml");

        reverseEngineerPlanCmd.AddArgument(snapshotArg);
        reverseEngineerPlanCmd.AddOption(outputOpt);
        reverseEngineerPlanCmd.AddOption(outDirOpt);
        reverseEngineerPlanCmd.AddOption(overwriteOpt);
        reverseEngineerPlanCmd.AddOption(nameOpt);
        reverseEngineerPlanCmd.AddOption(descriptionOpt);

        reverseEngineerPlanCmd.SetHandler((FileInfo snapshotFile, FileInfo? output, DirectoryInfo? outDir, bool overwrite, string? name, string? description) =>
        {
            CliHelpers.EnsureFileExists(snapshotFile, "Deployment snapshot file");

            if (output is not null && outDir is not null)
                throw new InvalidOperationException("Specify either -o/--out <file> or --out-dir <directory>, not both.");

            var snapshotJson = File.ReadAllText(snapshotFile.FullName);
            var snapshot = JsonSerializer.Deserialize<DeploymentSnapshot>(snapshotJson, CreateSnapshotOptions());
            if (snapshot is null)
                throw new InvalidOperationException($"Failed to parse snapshot JSON: {snapshotFile.FullName}");

            if (outDir is not null)
            {
                var dirPath = outDir.FullName;
                if (string.IsNullOrWhiteSpace(dirPath))
                    throw new InvalidOperationException("Invalid --out-dir value.");

                dirPath = Path.GetFullPath(dirPath);
                Directory.CreateDirectory(dirPath);

                var baseDataclassesPath = new FileInfo(Path.Combine(dirPath, "base-dataclasses.yaml"));
                var basePlatformsPath = new FileInfo(Path.Combine(dirPath, "base-platforms.yaml"));
                var orgTeamsPath = new FileInfo(Path.Combine(dirPath, "org-teams.yaml"));
                var orgZonesPath = new FileInfo(Path.Combine(dirPath, "org-zones.yaml"));
                var orgEnvironmentsPath = new FileInfo(Path.Combine(dirPath, "org-environments.yaml"));
                var flightplanPath = new FileInfo(Path.Combine(dirPath, "flightplan.yaml"));

                var files = new[]
                {
                    baseDataclassesPath,
                    basePlatformsPath,
                    orgTeamsPath,
                    orgZonesPath,
                    orgEnvironmentsPath,
                    flightplanPath
                };

                if (!overwrite)
                {
                    var existing = files.Where(f => f.Exists || Directory.Exists(f.FullName)).Select(f => f.FullName).ToList();
                    if (existing.Count > 0)
                    {
                        Console.Error.WriteLine("error: Refusing to overwrite existing file(s). Pass --overwrite to replace them:");
                        foreach (var p in existing)
                            Console.Error.WriteLine($"  - {p}");
                        Environment.Exit(1);
                    }
                }

                // Write shared defaults (so the generated folder is immediately publish-ready).
                CliHelpers.WriteOutputTextFile(baseDataclassesPath, ReadEmbeddedText(EmbeddedBaseDataclassesResourceName), overwrite);
                CliHelpers.WriteOutputTextFile(basePlatformsPath, ReadEmbeddedText(EmbeddedBasePlatformsResourceName), overwrite);
                CliHelpers.WriteOutputTextFile(orgTeamsPath, ReadEmbeddedText(EmbeddedOrgTeamsResourceName), overwrite);
                CliHelpers.WriteOutputTextFile(orgZonesPath, ReadEmbeddedText(EmbeddedOrgZonesResourceName), overwrite);

                // Generate org-environments.yaml from snapshot env ids (more useful than the template default).
                CliHelpers.WriteOutputTextFile(orgEnvironmentsPath, BuildOrgEnvironmentsYaml(snapshot), overwrite);

                // Generate a flightplan.yaml that uses those files.
                CliHelpers.WriteOutputTextFile(
                    flightplanPath,
                    BuildYamlUsingDefaults(snapshot, snapshotFile.Name, name, description),
                    overwrite);

                Console.WriteLine($"✔ Wrote reverse-engineered Flight Plan folder: {dirPath}");
                Console.WriteLine($"✔ Created: {flightplanPath.Name}");
                Console.WriteLine("✔ Next steps:");
                Console.WriteLine($"  - flightplan validate plan {flightplanPath.FullName}");
                Console.WriteLine($"  - flightplan publish {flightplanPath.FullName} <snapshot.json>");
                return;
            }

            var yaml = BuildYamlSelfContained(snapshot, snapshotFile.Name, name, description);

            if (output is null)
            {
                Console.WriteLine(yaml);
                return;
            }

            CliHelpers.WriteOutputTextFile(output, yaml, overwrite);
            Console.WriteLine($"✔ Wrote reverse-engineered Flight Plan YAML: {output.FullName}");
        }, snapshotArg, outputOpt, outDirOpt, overwriteOpt, nameOpt, descriptionOpt);
    }

    private static JsonSerializerOptions CreateSnapshotOptions()
    {
        var snapshotOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        };
        snapshotOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return snapshotOptions;
    }

    private static string BuildOrgEnvironmentsYaml(DeploymentSnapshot snapshot)
    {
        var envIds = snapshot.Environments
            .Select(e => e.EnvironmentId)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        static string? TryGetEnvironmentDescription(DeploymentSnapshot snapshot, string envId)
        {
            var env = snapshot.Environments.FirstOrDefault(e => string.Equals(e.EnvironmentId, envId, StringComparison.Ordinal));
            if (env is null)
                return null;

            if (!string.IsNullOrWhiteSpace(env.Description))
                return env.Description;

            foreach (var svc in env.Services)
            {
                var name = svc.Evidence?.Parameters?["environmentName"]?.GetValue<string?>();
                if (!string.IsNullOrWhiteSpace(name))
                    return name;
            }

            return null;
        }

        // Prefer stable, readable internal IDs (matching samples), but keep
        // exact mapping to snapshot IDs via environments[].foreignRefs.
        var envIdMap = CreateStableIdMap(
            envIds,
            foreignId => (TryDeriveFriendlyIdFromForeignId(foreignId, kind: "environment"), foreignId),
            prefix: "env");

        var sb = new StringBuilder();
        sb.AppendLine("# -------------------------------------------------------------------");
        sb.AppendLine("# ENVIRONMENTS (reverse-engineered from snapshot)");
        sb.AppendLine("# -------------------------------------------------------------------");
        sb.AppendLine("environments:");

        if (envIds.Count == 0)
        {
            sb.AppendLine("  {} # No environments were found in the snapshot");
            return sb.ToString();
        }

        foreach (var envId in envIds)
        {
            var internalId = envIdMap[envId];
            var envName = TryGetEnvironmentDescription(snapshot, envId);
            sb.AppendLine($"  {YamlKey(internalId)}:");
            sb.AppendLine($"    description: {YamlDoubleQuote(string.IsNullOrWhiteSpace(envName) ? "Reverse-engineered environment" : envName)}");
            sb.AppendLine("    foreignRefs:");
            sb.AppendLine($"      - {envId}");
        }

        return sb.ToString();
    }

    private static string BuildYamlUsingDefaults(DeploymentSnapshot snapshot, string snapshotFileName, string? name, string? description)
    {
        var serviceToEnvs = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var serviceToVersions = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var serviceToDescription = new Dictionary<string, string>(StringComparer.Ordinal);

        var snapshotServiceIds = new List<string>();
        var seenSnapshotServiceIds = new HashSet<string>(StringComparer.Ordinal);

        var snapshotEnvironmentIds = new List<string>();
        var seenSnapshotEnvironmentIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var env in snapshot.Environments)
        {
            if (string.IsNullOrWhiteSpace(env.EnvironmentId))
                continue;

            if (seenSnapshotEnvironmentIds.Add(env.EnvironmentId))
                snapshotEnvironmentIds.Add(env.EnvironmentId);

            foreach (var svc in env.Services)
            {
                if (string.IsNullOrWhiteSpace(svc.ServiceId))
                    continue;

                if (!string.IsNullOrWhiteSpace(svc.Description) && !serviceToDescription.ContainsKey(svc.ServiceId))
                    serviceToDescription[svc.ServiceId] = svc.Description;

                if (seenSnapshotServiceIds.Add(svc.ServiceId))
                    snapshotServiceIds.Add(svc.ServiceId);

                if (!serviceToEnvs.TryGetValue(svc.ServiceId, out var envSet))
                {
                    envSet = new(StringComparer.Ordinal);
                    serviceToEnvs[svc.ServiceId] = envSet;
                }
                envSet.Add(env.EnvironmentId);

                if (!serviceToVersions.TryGetValue(svc.ServiceId, out var versionSet))
                {
                    versionSet = new(StringComparer.Ordinal);
                    serviceToVersions[svc.ServiceId] = versionSet;
                }

                if (!string.IsNullOrWhiteSpace(svc.Version))
                    versionSet.Add(svc.Version);
            }
        }

        // Create friendly, stable internal IDs that map to snapshot IDs via foreignRefs.
        var environmentIdMap = CreateStableIdMap(
            snapshotEnvironmentIds,
            foreignId => (TryDeriveFriendlyIdFromForeignId(foreignId, kind: "environment"), foreignId),
            prefix: "env");

        var serviceIdMap = CreateStableIdMap(
            snapshotServiceIds,
            foreignId => (TryDeriveFriendlyIdFromForeignId(foreignId, kind: "service"), foreignId),
            prefix: "svc");

        var serviceIds = snapshotServiceIds
            .Select(sid => serviceIdMap[sid])
            .Distinct(StringComparer.Ordinal)
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();

        var appName = string.IsNullOrWhiteSpace(name)
            ? (string.IsNullOrWhiteSpace(snapshot.Source)
                ? "Reverse-engineered application"
                : $"Reverse-engineered from {snapshot.Source}")
            : name;

        var appDescription = string.IsNullOrWhiteSpace(description)
            ? $"Reverse-engineered from snapshot '{snapshotFileName}' generated at {snapshot.GeneratedAt:O}."
            : description;

        var sb = new StringBuilder();

        sb.AppendLine("# ===================================================================");
        sb.AppendLine("# FLIGHT PLAN v1");
        sb.AppendLine("# Reverse-engineered from a deployment snapshot");
        sb.AppendLine("# ===================================================================");
        sb.AppendLine();

        sb.AppendLine("application:");
        sb.AppendLine($"  name: {YamlDoubleQuote(appName)}");
        sb.AppendLine($"  description: {YamlDoubleQuote(appDescription)}");
        sb.AppendLine();

        sb.AppendLine("uses:");
        sb.AppendLine("  - ./base-dataclasses.yaml");
        sb.AppendLine("  - ./base-platforms.yaml");
        sb.AppendLine("  - ./org-zones.yaml");
        sb.AppendLine("  - ./org-environments.yaml");
        sb.AppendLine("  - ./org-teams.yaml");
        sb.AppendLine();

        sb.AppendLine("services:");
        if (serviceIds.Count == 0)
        {
            // Important: compiler expects `services` to exist even if empty.
            sb.AppendLine("  {} # No services were found in the snapshot");
        }
        else
        {
            foreach (var internalServiceId in serviceIds)
            {
                var snapshotIdsForThisInternal = serviceIdMap
                    .Where(kvp => string.Equals(kvp.Value, internalServiceId, StringComparison.Ordinal))
                    .Select(kvp => kvp.Key)
                    .OrderBy(x => x, StringComparer.Ordinal)
                    .ToList();

                sb.AppendLine($"  {YamlKey(internalServiceId)}:");
                var primaryForeign = snapshotIdsForThisInternal.FirstOrDefault();

                string? inferredDescription = null;
                foreach (var fr in snapshotIdsForThisInternal)
                {
                    if (serviceToDescription.TryGetValue(fr, out var d) && !string.IsNullOrWhiteSpace(d))
                    {
                        inferredDescription = d;
                        break;
                    }
                }

                var fallbackDescription = string.IsNullOrWhiteSpace(primaryForeign)
                    ? "Reverse-engineered service"
                    : $"Reverse-engineered service ({primaryForeign})";

                sb.AppendLine($"    description: {YamlDoubleQuote(string.IsNullOrWhiteSpace(inferredDescription) ? fallbackDescription : inferredDescription)}");
                sb.AppendLine("    zone: zone://internal");
                sb.AppendLine("    owner: team://backend");
                sb.AppendLine("    foreignRefs:");
                foreach (var fr in snapshotIdsForThisInternal)
                    sb.AppendLine($"      - {fr}");
                    //sb.AppendLine($"      - {YamlSingleQuote(fr)}");

                // // Helpful breadcrumbs without introducing new YAML schema concepts.
                // var snapshotServiceIdsForInternal = snapshotIdsForThisInternal;
                // var envs = new HashSet<string>(StringComparer.Ordinal);
                // foreach (var snapServiceId in snapshotServiceIdsForInternal)
                // {
                //     if (!serviceToEnvs.TryGetValue(snapServiceId, out var envSet))
                //         continue;
                //     foreach (var envForeign in envSet)
                //         envs.Add(environmentIdMap.TryGetValue(envForeign, out var mapped) ? mapped : envForeign);
                // }

                // var versions = new HashSet<string>(StringComparer.Ordinal);
                // foreach (var snapServiceId in snapshotServiceIdsForInternal)
                // {
                //     if (!serviceToVersions.TryGetValue(snapServiceId, out var versionSet))
                //         continue;
                //     foreach (var v in versionSet)
                //         versions.Add(v);
                // }

                // if (envs.Count > 0)
                //     sb.AppendLine($"    # Observed environments: {string.Join(", ", envs.OrderBy(x => x, StringComparer.Ordinal))}");
                // if (versions.Count > 0)
                //     sb.AppendLine($"    # Observed versions: {string.Join(", ", versions.OrderBy(x => x, StringComparer.Ordinal))}");
            }
        }

        return sb.ToString();
    }

    private static string BuildYamlSelfContained(DeploymentSnapshot snapshot, string snapshotFileName, string? name, string? description)
    {
        // The self-contained variant avoids `uses` to ensure compilation doesn't fail due to missing files.
        // It intentionally DOES NOT emit top-level teams/zones/environments (compiler has known quirks
        // when those are inline).
        return BuildYamlUsingDefaults(snapshot, snapshotFileName, name, description)
            .Replace("uses:\n  - ./base-dataclasses.yaml\n  - ./base-platforms.yaml\n  - ./org-zones.yaml\n  - ./org-environments.yaml\n  - ./org-teams.yaml\n\n", string.Empty, StringComparison.Ordinal);
    }

    private static string YamlKeyOrScalar(string value)
    {
        // When emitting list items we can safely emit as a scalar.
        // Using the same key-safe logic keeps output stable if env IDs contain special chars.
        return YamlKey(value);
    }

    private static Dictionary<string, string> CreateStableIdMap(
        List<string> foreignIds,
        Func<string, (string? candidate, string foreign)> candidateFactory,
        string prefix)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var used = new HashSet<string>(StringComparer.Ordinal);

        foreach (var foreignId in foreignIds)
        {
            var (candidate, foreign) = candidateFactory(foreignId);
            var baseId = Slugify(candidate);
            if (string.IsNullOrWhiteSpace(baseId))
                baseId = Slugify(foreignId);
            if (string.IsNullOrWhiteSpace(baseId))
                baseId = prefix;

            var unique = baseId;
            var suffix = 2;
            while (!used.Add(unique))
            {
                unique = $"{baseId}-{suffix}";
                suffix++;
            }

            map[foreign] = unique;
        }

        return map;
    }

    private static string? TryDeriveFriendlyIdFromForeignId(string foreignId, string kind)
    {
        if (string.IsNullOrWhiteSpace(foreignId))
            return null;

        var sep = foreignId.IndexOf("://", StringComparison.Ordinal);
        var scheme = sep >= 0 ? foreignId[..sep] : null;
        var rest = sep >= 0 ? foreignId[(sep + 3)..] : foreignId;

        var parts = rest.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
            return null;

        // Special-case common Octopus shapes so IDs look like samples.
        if (string.Equals(scheme, "octopus", StringComparison.OrdinalIgnoreCase))
        {
            if (parts.Length >= 2 && string.Equals(parts[0], "projects", StringComparison.OrdinalIgnoreCase))
                return parts[1];

            if (parts.Length >= 3 && string.Equals(parts[0], "services", StringComparison.OrdinalIgnoreCase))
                return $"{parts[1]}-{parts[2]}";

            if (parts.Length >= 2 && string.Equals(parts[0], "environments", StringComparison.OrdinalIgnoreCase))
                return parts[1];

            return parts[^1];
        }

        // Generic fallback: last segment.
        return parts[^1];
    }

    private static string Slugify(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var sb = new StringBuilder(value.Length);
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

        var s = sb.ToString().Trim('-');
        return s;
    }

    private static string ReadEmbeddedText(string resourceName)
    {
        var assembly = typeof(ReverseEngineerPlanCommand).Assembly;
        using var stream = assembly.GetManifestResourceStream(resourceName);
        if (stream is null)
        {
            var available = assembly.GetManifestResourceNames();
            var availableMsg = available.Length == 0 ? "(none)" : string.Join(", ", available);
            throw new InvalidOperationException(
                $"Embedded resource not found: '{resourceName}'. Available resources: {availableMsg}");
        }

        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static string YamlKey(string key)
    {
        // YAML plain keys are permissive, but quoting keeps this robust.
        // We'll keep common/simple IDs unquoted for readability.
        if (IsSimpleId(key))
            return key;

        return YamlSingleQuote(key);
    }

    private static string YamlSingleQuote(string value)
    {
        // YAML single-quote escaping: '' for a literal '
        return "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
    }

    private static string YamlDoubleQuote(string value)
    {
        // Keep this minimal; escape backslash and double-quote.
        var escaped = value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal);
        return "\"" + escaped + "\"";
    }

    private static bool IsSimpleId(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        foreach (var ch in value)
        {
            var ok =
                (ch >= 'a' && ch <= 'z') ||
                (ch >= 'A' && ch <= 'Z') ||
                (ch >= '0' && ch <= '9') ||
                ch == '-' ||
                ch == '_';

            if (!ok)
                return false;
        }

        return true;
    }
}
