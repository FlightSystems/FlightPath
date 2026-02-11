using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Nodes;
using FlightPath.Models;
using FlightPlan;

namespace FlightPath;

internal static class DiffSnapshotsCommand
{
    internal static void Configure(Command diffSnapshotsCmd)
    {
        var baseSnapshotArg = new Argument<FileInfo>(
            name: "base",
            description: "Base/original deployment snapshot JSON file");

        var targetSnapshotArg = new Argument<FileInfo>(
            name: "target",
            description: "Target/comparison deployment snapshot JSON file");

        var outputOpt = new Option<FileInfo?>(
            aliases: ["-o", "--out"],
            description: "Output diff JSON file (defaults to textual report if omitted)");

        var overwriteOpt = new Option<bool>(
            name: "--overwrite",
            description: "Overwrite the output file if it already exists")
        {
            IsRequired = false
        };

        diffSnapshotsCmd.AddArgument(baseSnapshotArg);
        diffSnapshotsCmd.AddArgument(targetSnapshotArg);
        diffSnapshotsCmd.AddOption(outputOpt);
        diffSnapshotsCmd.AddOption(overwriteOpt);

        diffSnapshotsCmd.SetHandler(
            (FileInfo baseSnapshotFile, FileInfo targetSnapshotFile, FileInfo? outputFile, bool overwrite) =>
            {
                try
                {
                    // Validate inputs
                    CliHelpers.EnsureFileExists(baseSnapshotFile, "Base snapshot file");
                    CliHelpers.EnsureFileExists(targetSnapshotFile, "Target snapshot file");

                    // Detect snapshot types
                    var baseKind = DetectSnapshotKind(baseSnapshotFile);
                    var targetKind = DetectSnapshotKind(targetSnapshotFile);

                    if (baseKind != targetKind)
                    {
                        Console.Error.WriteLine($"error: Cannot compare different snapshot types. Base is '{baseKind}', target is '{targetKind}'.");
                        Environment.Exit(1);
                        return;
                    }

                    SnapshotDiff diff;

                    if (baseKind == "OpenApiSnapshot")
                    {
                        // Load OpenAPI snapshots
                        Console.WriteLine($"Loading OpenAPI base snapshot: {baseSnapshotFile.FullName}");
                        var baseSnapshot = LoadOpenApiSnapshot(baseSnapshotFile);

                        Console.WriteLine($"Loading OpenAPI target snapshot: {targetSnapshotFile.FullName}");
                        var targetSnapshot = LoadOpenApiSnapshot(targetSnapshotFile);

                        // Compute OpenAPI diff
                        Console.WriteLine("Computing OpenAPI diff...");
                        var diffService = new DeploymentSnapshotDiffService();
                        diff = diffService.ComputeOpenApiDiff(baseSnapshot, targetSnapshot);
                    }
                    else
                    {
                        // Load deployment snapshots
                        Console.WriteLine($"Loading base snapshot: {baseSnapshotFile.FullName}");
                        var baseSnapshot = LoadDeploymentSnapshot(baseSnapshotFile);

                        Console.WriteLine($"Loading target snapshot: {targetSnapshotFile.FullName}");
                        var targetSnapshot = LoadDeploymentSnapshot(targetSnapshotFile);

                        // Compute deployment diff
                        Console.WriteLine("Computing diff...");
                        var diffService = new DeploymentSnapshotDiffService();
                        diff = diffService.ComputeDiff(baseSnapshot, targetSnapshot);
                    }

                    // Write output
                    if (outputFile != null)
                    {
                        // Serialize to JSON and write to file
                        var options = new JsonSerializerOptions
                        {
                            WriteIndented = true,
                            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
                        };

                        var jsonOutput = JsonSerializer.Serialize(diff, options);
                        CliHelpers.EnsureOutputFileWritable(outputFile, overwrite);
                        File.WriteAllText(outputFile.FullName, jsonOutput);
                        Console.WriteLine($"✔ Diff written to: {outputFile.FullName}");
                        
                        if (diff.Kind == SnapshotDiff.OpenApiDiffKind)
                            PrintOpenApiDiffSummary(diff);
                        else
                            PrintDiffSummary(diff);
                    }
                    else
                    {
                        // Display textual report
                        if (diff.Kind == SnapshotDiff.OpenApiDiffKind)
                            PrintOpenApiTextualReport(diff);
                        else
                            PrintTextualReport(diff);
                    }
                }
                catch (JsonException ex)
                {
                    Console.Error.WriteLine($"error: Invalid JSON: {ex.Message}");
                    Environment.Exit(1);
                }
                catch (InvalidOperationException ex)
                {
                    Console.Error.WriteLine($"error: {ex.Message}");
                    Environment.Exit(1);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"error: {ex.Message}");
                    Environment.Exit(1);
                }
            },
            baseSnapshotArg,
            targetSnapshotArg,
            outputOpt,
            overwriteOpt);
    }

    private static string DetectSnapshotKind(FileInfo snapshotFile)
    {
        var jsonText = File.ReadAllText(snapshotFile.FullName);
        var doc = JsonNode.Parse(jsonText);
        
        if (doc is JsonObject obj && obj.TryGetPropertyValue("kind", out var kindNode))
        {
            return kindNode?.GetValue<string>() ?? "DeploymentSnapshot";
        }

        return "DeploymentSnapshot";
    }

    private static DeploymentSnapshot LoadDeploymentSnapshot(FileInfo snapshotFile)
    {
        var jsonText = File.ReadAllText(snapshotFile.FullName);
        
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
        };
        
        var snapshot = JsonSerializer.Deserialize<DeploymentSnapshot>(jsonText, options);

        if (snapshot == null)
        {
            throw new InvalidOperationException($"Failed to deserialize snapshot: {snapshotFile.FullName}");
        }

        return snapshot;
    }

    private static OpenApiSnapshot LoadOpenApiSnapshot(FileInfo snapshotFile)
    {
        var jsonText = File.ReadAllText(snapshotFile.FullName);
        
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        };
        
        var snapshot = JsonSerializer.Deserialize<OpenApiSnapshot>(jsonText, options);

        if (snapshot == null)
        {
            throw new InvalidOperationException($"Failed to deserialize OpenAPI snapshot: {snapshotFile.FullName}");
        }

        return snapshot;
    }

    private static void PrintDiffSummary(SnapshotDiff diff)
    {
        Console.WriteLine();
        Console.WriteLine("Diff Summary:");
        Console.WriteLine($"  Base:   {diff.BaseSnapshot.Source} (generated {diff.BaseSnapshot.GeneratedAt})");
        Console.WriteLine($"  Target: {diff.TargetSnapshot.Source} (generated {diff.TargetSnapshot.GeneratedAt})");
        Console.WriteLine();

        if (diff.Environments == null)
        {
            Console.WriteLine("  No environment data available.");
            return;
        }

        var totalAdded = 0;
        var totalRemoved = 0;
        var totalModified = 0;
        var totalUnchanged = 0;

        foreach (var env in diff.Environments)
        {
            foreach (var service in env.Services)
            {
                switch (service.Status)
                {
                    case DiffStatus.Added:
                        totalAdded++;
                        break;
                    case DiffStatus.Removed:
                        totalRemoved++;
                        break;
                    case DiffStatus.Modified:
                        totalModified++;
                        break;
                    case DiffStatus.Unchanged:
                        totalUnchanged++;
                        break;
                }
            }
        }

        Console.WriteLine($"  Environments: {diff.Environments.Count}");
        Console.WriteLine($"  Services Added: {totalAdded}");
        Console.WriteLine($"  Services Removed: {totalRemoved}");
        Console.WriteLine($"  Services Modified: {totalModified}");
        Console.WriteLine($"  Services Unchanged: {totalUnchanged}");
    }

    private static void PrintTextualReport(SnapshotDiff diff)
    {
        Console.WriteLine();
        Console.WriteLine("═══════════════════════════════════════════════════════════════════════");
        Console.WriteLine("                    DEPLOYMENT SNAPSHOT COMPARISON");
        Console.WriteLine("═══════════════════════════════════════════════════════════════════════");
        Console.WriteLine();
        Console.WriteLine($"Base Snapshot:   {diff.BaseSnapshot.Source}");
        Console.WriteLine($"                 Generated: {diff.BaseSnapshot.GeneratedAt:yyyy-MM-dd HH:mm:ss zzz}");
        Console.WriteLine();
        Console.WriteLine($"Target Snapshot: {diff.TargetSnapshot.Source}");
        Console.WriteLine($"                 Generated: {diff.TargetSnapshot.GeneratedAt:yyyy-MM-dd HH:mm:ss zzz}");
        Console.WriteLine();
        Console.WriteLine($"Compared At:     {diff.ComparedAt:yyyy-MM-dd HH:mm:ss zzz}");
        Console.WriteLine();

        if (diff.Environments == null)
        {
            Console.WriteLine("───────────────────────────────────────────────────────────────────────");
            Console.WriteLine("No environment data available.");
            Console.WriteLine("───────────────────────────────────────────────────────────────────────");
            Console.WriteLine();
            return;
        }

        var totalAdded = 0;
        var totalRemoved = 0;
        var totalModified = 0;
        var totalUnchanged = 0;

        foreach (var env in diff.Environments)
        {
            foreach (var service in env.Services)
            {
                switch (service.Status)
                {
                    case DiffStatus.Added:
                        totalAdded++;
                        break;
                    case DiffStatus.Removed:
                        totalRemoved++;
                        break;
                    case DiffStatus.Modified:
                        totalModified++;
                        break;
                    case DiffStatus.Unchanged:
                        totalUnchanged++;
                        break;
                }
            }
        }

        Console.WriteLine("───────────────────────────────────────────────────────────────────────");
        Console.WriteLine("SUMMARY");
        Console.WriteLine("───────────────────────────────────────────────────────────────────────");
        Console.WriteLine($"  Environments Compared: {diff.Environments.Count}");
        Console.WriteLine($"  Services Added:        {totalAdded}");
        Console.WriteLine($"  Services Removed:      {totalRemoved}");
        Console.WriteLine($"  Services Modified:     {totalModified}");
        Console.WriteLine($"  Services Unchanged:    {totalUnchanged}");
        Console.WriteLine();

        // Show details for each environment with changes
        var hasChanges = false;
        foreach (var env in diff.Environments)
        {
            var envAdded = env.Services.Count(s => s.Status == DiffStatus.Added);
            var envRemoved = env.Services.Count(s => s.Status == DiffStatus.Removed);
            var envModified = env.Services.Count(s => s.Status == DiffStatus.Modified);

            if (envAdded > 0 || envRemoved > 0 || envModified > 0)
            {
                hasChanges = true;
                Console.WriteLine("───────────────────────────────────────────────────────────────────────");
                Console.WriteLine($"ENVIRONMENT: {env.EnvironmentId}");
                Console.WriteLine("───────────────────────────────────────────────────────────────────────");
                Console.WriteLine();

                // Show added services
                var addedServices = env.Services.Where(s => s.Status == DiffStatus.Added).ToList();
                if (addedServices.Any())
                {
                    Console.WriteLine($"  ✚ ADDED ({addedServices.Count}):");
                    foreach (var service in addedServices)
                    {
                        Console.WriteLine($"    • {service.ServiceId}");
                        Console.WriteLine($"      Version: {service.TargetVersion}");
                        if (service.TargetDeployedAt.HasValue)
                            Console.WriteLine($"      Deployed: {service.TargetDeployedAt.Value:yyyy-MM-dd HH:mm:ss zzz}");
                        Console.WriteLine();
                    }
                }

                // Show removed services
                var removedServices = env.Services.Where(s => s.Status == DiffStatus.Removed).ToList();
                if (removedServices.Any())
                {
                    Console.WriteLine($"  ✖ REMOVED ({removedServices.Count}):");
                    foreach (var service in removedServices)
                    {
                        Console.WriteLine($"    • {service.ServiceId}");
                        Console.WriteLine($"      Version: {service.BaseVersion}");
                        Console.WriteLine();
                    }
                }

                // Show modified services
                var modifiedServices = env.Services.Where(s => s.Status == DiffStatus.Modified).ToList();
                if (modifiedServices.Any())
                {
                    Console.WriteLine($"  ✎ MODIFIED ({modifiedServices.Count}):");
                    foreach (var service in modifiedServices)
                    {
                        Console.WriteLine($"    • {service.ServiceId}");
                        
                        if (service.VersionChanged)
                        {
                            Console.WriteLine($"      Version: {service.BaseVersion} → {service.TargetVersion}");
                        }
                        
                        if (service.DeployedAtChanged)
                        {
                            var baseTime = service.BaseDeployedAt?.ToString("yyyy-MM-dd HH:mm:ss") ?? "n/a";
                            var targetTime = service.TargetDeployedAt?.ToString("yyyy-MM-dd HH:mm:ss") ?? "n/a";
                            Console.WriteLine($"      Deployed: {baseTime} → {targetTime}");
                        }
                        
                        if (service.DeployedByChanged)
                        {
                            var baseBy = service.BaseDeployedBy?.DisplayName ?? service.BaseDeployedBy?.Id ?? "n/a";
                            var targetBy = service.TargetDeployedBy?.DisplayName ?? service.TargetDeployedBy?.Id ?? "n/a";
                            Console.WriteLine($"      Deployed By: {baseBy} → {targetBy}");
                        }
                        
                        Console.WriteLine();
                    }
                }
            }
        }

        if (!hasChanges)
        {
            Console.WriteLine("───────────────────────────────────────────────────────────────────────");
            Console.WriteLine("No changes detected between snapshots.");
            Console.WriteLine("───────────────────────────────────────────────────────────────────────");
        }

        Console.WriteLine();
    }

    private static void PrintOpenApiDiffSummary(SnapshotDiff diff)
    {
        Console.WriteLine();
        Console.WriteLine("OpenAPI Diff Summary:");
        Console.WriteLine($"  Service:     {diff.ServiceId}");
        Console.WriteLine($"  Environment: {diff.EnvironmentId}");
        Console.WriteLine($"  Base:        {diff.BaseSnapshot.Source} (generated {diff.BaseSnapshot.GeneratedAt})");
        Console.WriteLine($"  Target:      {diff.TargetSnapshot.Source} (generated {diff.TargetSnapshot.GeneratedAt})");
        Console.WriteLine();

        if (diff.OpenApiUrlChanged == true)
        {
            Console.WriteLine($"  URL Changed: {diff.BaseOpenApiUrl} → {diff.TargetOpenApiUrl}");
        }

        if (diff.OpenApiSpecChanged == true && diff.OpenApiDiff != null)
        {
            var d = diff.OpenApiDiff;
            Console.WriteLine("  Specification Changes:");
            
            if (d.VersionChanged)
            {
                Console.WriteLine($"    Version: {d.BaseVersion} → {d.TargetVersion}");
            }
            
            if (d.TitleChanged)
            {
                Console.WriteLine($"    Title: {d.BaseTitle} → {d.TargetTitle}");
            }
            
            Console.WriteLine($"    Paths Added:    {d.PathsAdded}");
            Console.WriteLine($"    Paths Removed:  {d.PathsRemoved}");
            Console.WriteLine($"    Paths Modified: {d.PathsModified}");

            if (d.DetailedChanges is JsonObject details &&
                details.TryGetPropertyValue("paths", out var pathsNode) &&
                pathsNode is JsonObject paths)
            {
                static List<string> ReadStringArray(JsonObject obj, string key)
                {
                    if (!obj.TryGetPropertyValue(key, out var node) || node is not JsonArray arr)
                        return [];

                    var result = new List<string>();
                    foreach (var item in arr)
                    {
                        if (item is JsonValue v)
                        {
                            var s = v.GetValue<string?>();
                            if (!string.IsNullOrWhiteSpace(s))
                                result.Add(s);
                        }
                    }
                    return result;
                }

                var added = ReadStringArray(paths, "added");
                var removed = ReadStringArray(paths, "removed");

                if (added.Count > 0)
                {
                    Console.WriteLine();
                    Console.WriteLine("    Added Paths:");
                    foreach (var p in added.Take(10))
                        Console.WriteLine($"      + {p}");
                    if (added.Count > 10)
                        Console.WriteLine($"      … ({added.Count - 10} more)");
                }

                if (removed.Count > 0)
                {
                    Console.WriteLine();
                    Console.WriteLine("    Removed Paths:");
                    foreach (var p in removed.Take(10))
                        Console.WriteLine($"      - {p}");
                    if (removed.Count > 10)
                        Console.WriteLine($"      … ({removed.Count - 10} more)");
                }

                if (paths.TryGetPropertyValue("modified", out var modifiedNode) && modifiedNode is JsonArray modified)
                {
                    var printedAny = false;
                    var count = 0;
                    foreach (var item in modified)
                    {
                        if (item is not JsonObject o) continue;
                        if (!o.TryGetPropertyValue("path", out var pathNode) || pathNode is not JsonValue pv) continue;

                        var path = pv.GetValue<string?>();
                        if (string.IsNullOrWhiteSpace(path)) continue;

                        var addedMethods = ReadStringArray(o, "methodsAdded");
                        var removedMethods = ReadStringArray(o, "methodsRemoved");

                        var modifiedMethods = new List<string>();
                        if (o.TryGetPropertyValue("methodsModified", out var mm) && mm is JsonArray mmArr)
                        {
                            foreach (var m in mmArr)
                            {
                                if (m is not JsonObject mo) continue;
                                if (mo.TryGetPropertyValue("method", out var mn) && mn is JsonValue mv)
                                {
                                    var s = mv.GetValue<string?>();
                                    if (!string.IsNullOrWhiteSpace(s))
                                        modifiedMethods.Add(s);
                                }
                            }
                        }

                        if (addedMethods.Count == 0 && removedMethods.Count == 0 && modifiedMethods.Count == 0)
                            continue;

                        if (!printedAny)
                        {
                            Console.WriteLine();
                            Console.WriteLine("    Modified Paths:");
                            printedAny = true;
                        }

                        var parts = new List<string>();
                        if (addedMethods.Count > 0) parts.Add($"+[{string.Join(", ", addedMethods)}]");
                        if (removedMethods.Count > 0) parts.Add($"-[{string.Join(", ", removedMethods)}]");
                        if (modifiedMethods.Count > 0) parts.Add($"~[{string.Join(", ", modifiedMethods)}]");

                        Console.WriteLine($"      ~ {path} {string.Join(" ", parts)}");

                        count++;
                        if (count >= 10)
                        {
                            Console.WriteLine("      … (more modified paths not shown)");
                            break;
                        }
                    }
                }
            }
        }
        else if (diff.OpenApiSpecChanged == false)
        {
            Console.WriteLine("  No specification changes detected.");
        }
    }

    private static void PrintOpenApiTextualReport(SnapshotDiff diff)
    {
        Console.WriteLine();
        Console.WriteLine("═══════════════════════════════════════════════════════════════════════");
        Console.WriteLine("                    OPENAPI SNAPSHOT COMPARISON");
        Console.WriteLine("═══════════════════════════════════════════════════════════════════════");
        Console.WriteLine();
        Console.WriteLine($"Service:         {diff.ServiceId}");
        Console.WriteLine($"Environment:     {diff.EnvironmentId}");
        Console.WriteLine();
        Console.WriteLine($"Base Snapshot:   {diff.BaseSnapshot.Source}");
        Console.WriteLine($"                 Generated: {diff.BaseSnapshot.GeneratedAt:yyyy-MM-dd HH:mm:ss zzz}");
        Console.WriteLine($"                 URL: {diff.BaseOpenApiUrl}");
        Console.WriteLine();
        Console.WriteLine($"Target Snapshot: {diff.TargetSnapshot.Source}");
        Console.WriteLine($"                 Generated: {diff.TargetSnapshot.GeneratedAt:yyyy-MM-dd HH:mm:ss zzz}");
        Console.WriteLine($"                 URL: {diff.TargetOpenApiUrl}");
        Console.WriteLine();
        Console.WriteLine($"Compared At:     {diff.ComparedAt:yyyy-MM-dd HH:mm:ss zzz}");
        Console.WriteLine();

        Console.WriteLine("───────────────────────────────────────────────────────────────────────");
        Console.WriteLine("SUMMARY");
        Console.WriteLine("───────────────────────────────────────────────────────────────────────");

        if (diff.OpenApiUrlChanged == true)
        {
            Console.WriteLine("  ⚠ OpenAPI URL Changed:");
            Console.WriteLine($"    From: {diff.BaseOpenApiUrl}");
            Console.WriteLine($"    To:   {diff.TargetOpenApiUrl}");
            Console.WriteLine();
        }

        if (diff.OpenApiSpecChanged == true && diff.OpenApiDiff != null)
        {
            var d = diff.OpenApiDiff;
            Console.WriteLine("  ✎ Specification Changed:");
            Console.WriteLine();

            if (d.VersionChanged)
            {
                Console.WriteLine($"    API Version:     {d.BaseVersion} → {d.TargetVersion}");
            }

            if (d.TitleChanged)
            {
                Console.WriteLine($"    API Title:       {d.BaseTitle} → {d.TargetTitle}");
            }

            Console.WriteLine();
            Console.WriteLine("    Endpoint Changes:");
            Console.WriteLine($"      Paths Added:    {d.PathsAdded}");
            Console.WriteLine($"      Paths Removed:  {d.PathsRemoved}");
            Console.WriteLine($"      Paths Modified: {d.PathsModified}");
            Console.WriteLine();

            if (d.DetailedChanges is JsonObject details &&
                details.TryGetPropertyValue("paths", out var pathsNode) &&
                pathsNode is JsonObject paths)
            {
                static List<string> ReadStringArray(JsonObject obj, string key)
                {
                    if (!obj.TryGetPropertyValue(key, out var node) || node is not JsonArray arr)
                        return [];

                    var result = new List<string>();
                    foreach (var item in arr)
                    {
                        if (item is JsonValue v)
                        {
                            var s = v.GetValue<string?>();
                            if (!string.IsNullOrWhiteSpace(s))
                                result.Add(s);
                        }
                    }
                    return result;
                }

                var added = ReadStringArray(paths, "added");
                var removed = ReadStringArray(paths, "removed");

                if (added.Count > 0)
                {
                    Console.WriteLine("    Added Paths:");
                    foreach (var p in added.Take(25))
                        Console.WriteLine($"      + {p}");
                    if (added.Count > 25)
                        Console.WriteLine($"      … ({added.Count - 25} more)");
                    Console.WriteLine();
                }

                if (removed.Count > 0)
                {
                    Console.WriteLine("    Removed Paths:");
                    foreach (var p in removed.Take(25))
                        Console.WriteLine($"      - {p}");
                    if (removed.Count > 25)
                        Console.WriteLine($"      … ({removed.Count - 25} more)");
                    Console.WriteLine();
                }

                if (paths.TryGetPropertyValue("modified", out var modifiedNode) && modifiedNode is JsonArray modified)
                {
                    var wroteHeader = false;
                    var count = 0;
                    foreach (var item in modified)
                    {
                        if (item is not JsonObject o) continue;
                        if (!o.TryGetPropertyValue("path", out var pathNode) || pathNode is not JsonValue pv) continue;

                        var path = pv.GetValue<string?>();
                        if (string.IsNullOrWhiteSpace(path)) continue;

                        var addedMethods = ReadStringArray(o, "methodsAdded");
                        var removedMethods = ReadStringArray(o, "methodsRemoved");

                        var modifiedMethods = new List<string>();
                        if (o.TryGetPropertyValue("methodsModified", out var mm) && mm is JsonArray mmArr)
                        {
                            foreach (var m in mmArr)
                            {
                                if (m is not JsonObject mo) continue;
                                if (mo.TryGetPropertyValue("method", out var mn) && mn is JsonValue mv)
                                {
                                    var s = mv.GetValue<string?>();
                                    if (!string.IsNullOrWhiteSpace(s))
                                        modifiedMethods.Add(s);
                                }
                            }
                        }

                        if (addedMethods.Count == 0 && removedMethods.Count == 0 && modifiedMethods.Count == 0)
                            continue;

                        if (!wroteHeader)
                        {
                            Console.WriteLine("    Modified Paths:");
                            wroteHeader = true;
                        }

                        Console.WriteLine($"      ~ {path}");
                        if (addedMethods.Count > 0)
                            Console.WriteLine($"        + Methods: {string.Join(", ", addedMethods)}");
                        if (removedMethods.Count > 0)
                            Console.WriteLine($"        - Methods: {string.Join(", ", removedMethods)}");
                        if (modifiedMethods.Count > 0)
                            Console.WriteLine($"        ~ Methods: {string.Join(", ", modifiedMethods)}");

                        count++;
                        if (count >= 25)
                        {
                            Console.WriteLine("        … (more modified paths not shown)");
                            break;
                        }
                    }

                    if (wroteHeader)
                        Console.WriteLine();
                }
            }

            if (d.PathsAdded == 0 && d.PathsRemoved == 0 && d.PathsModified == 0 && !d.VersionChanged && !d.TitleChanged)
            {
                Console.WriteLine("    Note: Specification changed but no major differences in paths or metadata detected.");
                Console.WriteLine();
            }
        }
        else if (diff.OpenApiSpecChanged == false)
        {
            Console.WriteLine("  ✔ No specification changes detected.");
            Console.WriteLine();
        }

        Console.WriteLine("───────────────────────────────────────────────────────────────────────");
        Console.WriteLine();
    }
}
