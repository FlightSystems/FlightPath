using System.CommandLine;
using System.Text.Json;
using FlightPath.Models;
using FlightPlan;

namespace FlightPath;

internal static class ValidateSnapshotCommand
{
    internal static void Configure(Command validateSnapshotCmd)
    {
        var snapshotArg = new Argument<FileInfo>(
            name: "snapshot",
            description: "Deployment snapshot JSON file to validate");

        validateSnapshotCmd.AddArgument(snapshotArg);

        validateSnapshotCmd.SetHandler((FileInfo snapshotFile) =>
        {
            try
            {
                CliHelpers.EnsureFileExists(snapshotFile, "Deployment snapshot file");

                var jsonText = File.ReadAllText(snapshotFile.FullName);

                using var doc = JsonDocument.Parse(jsonText);
                var errors = new List<string>();

                ValidateSnapshotRoot(doc.RootElement, errors);

                if (errors.Count > 0)
                {
                    Console.Error.WriteLine("error: Snapshot validation failed:");
                    foreach (var e in errors)
                        Console.Error.WriteLine($"  - {e}");
                    Environment.Exit(1);
                }

                Console.WriteLine("✔ Snapshot validated successfully.");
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
        }, snapshotArg);
    }

    private static void ValidateSnapshotRoot(JsonElement root, List<string> errors)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            errors.Add("$: expected object");
            return;
        }

        var allowedRoot = new HashSet<string>(StringComparer.Ordinal)
        {
            "apiVersion",
            "kind",
            "generatedAt",
            "source",
            "environments"
        };

        ValidateNoExtraProperties(root, "$", allowedRoot, errors);

        var apiVersion = GetRequiredString(root, "apiVersion", "$", errors);
        if (!string.IsNullOrWhiteSpace(apiVersion) && apiVersion != DeploymentSnapshot.ApiVersionValue)
            errors.Add($"$.apiVersion: expected '{DeploymentSnapshot.ApiVersionValue}'");

        var kind = GetRequiredString(root, "kind", "$", errors);
        if (!string.IsNullOrWhiteSpace(kind) && kind != DeploymentSnapshot.KindValue)
            errors.Add($"$.kind: expected '{DeploymentSnapshot.KindValue}'");

        var generatedAt = GetRequiredString(root, "generatedAt", "$", errors);
        if (!string.IsNullOrWhiteSpace(generatedAt) && !DateTimeOffset.TryParse(generatedAt, out _))
            errors.Add("$.generatedAt: expected date-time string");

        var source = GetRequiredString(root, "source", "$", errors);
        if (string.IsNullOrWhiteSpace(source) == false && source.Trim().Length == 0)
            errors.Add("$.source: must not be empty");

        if (!root.TryGetProperty("environments", out var envsEl))
        {
            errors.Add("$.environments: missing required property");
            return;
        }

        if (envsEl.ValueKind != JsonValueKind.Array)
        {
            errors.Add("$.environments: expected array");
            return;
        }

        var idx = 0;
        foreach (var envEl in envsEl.EnumerateArray())
        {
            ValidateEnvironment(envEl, $"$.environments[{idx}]", errors);
            idx++;
        }
    }

    private static void ValidateEnvironment(JsonElement env, string path, List<string> errors)
    {
        if (env.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"{path}: expected object");
            return;
        }

        var allowed = new HashSet<string>(StringComparer.Ordinal)
        {
            "environmentId",
            "services"
        };
        ValidateNoExtraProperties(env, path, allowed, errors);

        var envId = GetRequiredString(env, "environmentId", path, errors);
        if (!string.IsNullOrWhiteSpace(envId) && envId.Trim().Length == 0)
            errors.Add($"{path}.environmentId: must not be empty");

        if (!env.TryGetProperty("services", out var servicesEl))
        {
            errors.Add($"{path}.services: missing required property");
            return;
        }

        if (servicesEl.ValueKind != JsonValueKind.Array)
        {
            errors.Add($"{path}.services: expected array");
            return;
        }

        var idx = 0;
        foreach (var svcEl in servicesEl.EnumerateArray())
        {
            ValidateService(svcEl, $"{path}.services[{idx}]", errors);
            idx++;
        }
    }

    private static void ValidateService(JsonElement svc, string path, List<string> errors)
    {
        if (svc.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"{path}: expected object");
            return;
        }

        var allowed = new HashSet<string>(StringComparer.Ordinal)
        {
            "serviceId",
            "serviceKey",
            "description",
            "version",
            "deployedAt",
            "deployedBy",
            "deployedTo",
            "evidence"
        };
        ValidateNoExtraProperties(svc, path, allowed, errors);

        var serviceId = GetRequiredString(svc, "serviceId", path, errors);
        if (!string.IsNullOrWhiteSpace(serviceId) && serviceId.Trim().Length == 0)
            errors.Add($"{path}.serviceId: must not be empty");

        var version = GetRequiredString(svc, "version", path, errors);
        if (!string.IsNullOrWhiteSpace(version) && version.Trim().Length == 0)
            errors.Add($"{path}.version: must not be empty");

        if (svc.TryGetProperty("serviceKey", out var serviceKeyEl) && serviceKeyEl.ValueKind != JsonValueKind.Null)
        {
            if (serviceKeyEl.ValueKind != JsonValueKind.String)
                errors.Add($"{path}.serviceKey: expected string");
            else if (string.IsNullOrWhiteSpace(serviceKeyEl.GetString()))
                errors.Add($"{path}.serviceKey: must not be empty when present");
        }

        if (svc.TryGetProperty("description", out var descriptionEl) && descriptionEl.ValueKind != JsonValueKind.Null)
        {
            if (descriptionEl.ValueKind != JsonValueKind.String)
                errors.Add($"{path}.description: expected string");
            else if (string.IsNullOrWhiteSpace(descriptionEl.GetString()))
                errors.Add($"{path}.description: must not be empty when present");
        }

        if (svc.TryGetProperty("deployedAt", out var deployedAtEl))
        {
            if (deployedAtEl.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                errors.Add($"{path}.deployedAt: expected date-time string or null");
            else if (deployedAtEl.ValueKind == JsonValueKind.String)
            {
                var text = deployedAtEl.GetString();
                if (!string.IsNullOrWhiteSpace(text) && !DateTimeOffset.TryParse(text, out _))
                    errors.Add($"{path}.deployedAt: expected date-time string");
            }
        }

        if (svc.TryGetProperty("deployedBy", out var deployedByEl) && deployedByEl.ValueKind != JsonValueKind.Null)
        {
            ValidateDeployedBy(deployedByEl, $"{path}.deployedBy", errors);
        }

        if (svc.TryGetProperty("deployedTo", out var deployedToEl) && deployedToEl.ValueKind != JsonValueKind.Null)
        {
            ValidateDeployedTo(deployedToEl, $"{path}.deployedTo", errors);
        }

        if (svc.TryGetProperty("evidence", out var evidenceEl) && evidenceEl.ValueKind != JsonValueKind.Null)
        {
            ValidateEvidence(evidenceEl, $"{path}.evidence", errors);
        }
    }

    private static void ValidateDeployedBy(JsonElement deployedBy, string path, List<string> errors)
    {
        if (deployedBy.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"{path}: expected object");
            return;
        }

        var allowed = new HashSet<string>(StringComparer.Ordinal) { "type", "id", "displayName" };
        ValidateNoExtraProperties(deployedBy, path, allowed, errors);

        var type = GetRequiredString(deployedBy, "type", path, errors);
        if (!string.IsNullOrWhiteSpace(type))
        {
            var ok = type is "user" or "system" or "pipeline";
            if (!ok)
                errors.Add($"{path}.type: expected one of [user, system, pipeline]");
        }

        var id = GetRequiredString(deployedBy, "id", path, errors);
        if (!string.IsNullOrWhiteSpace(id) && id.Trim().Length == 0)
            errors.Add($"{path}.id: must not be empty");

        if (deployedBy.TryGetProperty("displayName", out var dnEl) && dnEl.ValueKind != JsonValueKind.Null && dnEl.ValueKind != JsonValueKind.String)
            errors.Add($"{path}.displayName: expected string");
    }

    private static void ValidateDeployedTo(JsonElement deployedTo, string path, List<string> errors)
    {
        if (deployedTo.ValueKind != JsonValueKind.Array)
        {
            errors.Add($"{path}: expected array");
            return;
        }

        var idx = 0;
        foreach (var target in deployedTo.EnumerateArray())
        {
            ValidateDeployedToTarget(target, $"{path}[{idx}]", errors);
            idx++;
        }

        if (idx == 0)
            errors.Add($"{path}: must not be empty");
    }

    private static void ValidateDeployedToTarget(JsonElement deployedTo, string path, List<string> errors)
    {
        if (deployedTo.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"{path}: expected object");
            return;
        }

        var allowed = new HashSet<string>(StringComparer.Ordinal)
        {
            "type",
            "id",
            "name",
            "cluster",
            "namespace",
            "kind"
        };
        ValidateNoExtraProperties(deployedTo, path, allowed, errors);

        var type = GetRequiredString(deployedTo, "type", path, errors);
        if (!string.IsNullOrWhiteSpace(type) && type.Trim().Length == 0)
            errors.Add($"{path}.type: must not be empty");

        ValidateOptionalString(deployedTo, "id", path, errors);
        ValidateOptionalString(deployedTo, "name", path, errors);
        ValidateOptionalString(deployedTo, "cluster", path, errors);
        ValidateOptionalString(deployedTo, "namespace", path, errors);
        ValidateOptionalString(deployedTo, "kind", path, errors);
    }

    private static void ValidateEvidence(JsonElement evidence, string path, List<string> errors)
    {
        if (evidence.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"{path}: expected object");
            return;
        }

        var allowed = new HashSet<string>(StringComparer.Ordinal)
        {
            "buildUrl",
            "jobName",
            "buildNumber",
            "commit",
            "parameters"
        };
        ValidateNoExtraProperties(evidence, path, allowed, errors);

        ValidateOptionalString(evidence, "buildUrl", path, errors);
        ValidateOptionalString(evidence, "jobName", path, errors);
        ValidateOptionalString(evidence, "commit", path, errors);

        if (evidence.TryGetProperty("buildNumber", out var bnEl) && bnEl.ValueKind != JsonValueKind.Null)
        {
            if (bnEl.ValueKind != JsonValueKind.Number || !bnEl.TryGetInt32(out _))
                errors.Add($"{path}.buildNumber: expected integer");
        }

        if (evidence.TryGetProperty("parameters", out var paramsEl) && paramsEl.ValueKind != JsonValueKind.Null)
        {
            if (paramsEl.ValueKind != JsonValueKind.Object)
                errors.Add($"{path}.parameters: expected object");
        }
    }

    private static void ValidateNoExtraProperties(JsonElement obj, string path, HashSet<string> allowed, List<string> errors)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (!allowed.Contains(prop.Name))
                errors.Add($"{path}: unknown property '{prop.Name}'");
        }
    }

    private static string? GetRequiredString(JsonElement obj, string propertyName, string path, List<string> errors)
    {
        if (!obj.TryGetProperty(propertyName, out var el))
        {
            errors.Add($"{path}.{propertyName}: missing required property");
            return null;
        }

        if (el.ValueKind != JsonValueKind.String)
        {
            errors.Add($"{path}.{propertyName}: expected string");
            return null;
        }

        return el.GetString();
    }

    private static void ValidateOptionalString(JsonElement obj, string propertyName, string path, List<string> errors)
    {
        if (!obj.TryGetProperty(propertyName, out var el) || el.ValueKind == JsonValueKind.Null)
            return;

        if (el.ValueKind != JsonValueKind.String)
            errors.Add($"{path}.{propertyName}: expected string");
    }
}
