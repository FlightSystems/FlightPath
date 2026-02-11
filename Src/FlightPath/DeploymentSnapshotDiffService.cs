using System.Text.Json.Nodes;
using FlightPath.Models;

namespace FlightPath;

#nullable enable

/// <summary>
/// Service for comparing two snapshots (DeploymentSnapshot or OpenApiSnapshot) and generating a diff object graph.
/// </summary>
public sealed class DeploymentSnapshotDiffService
{
    /// <summary>
    /// Compares two deployment snapshots and returns a comprehensive diff.
    /// </summary>
    /// <param name="baseSnapshot">The baseline/original snapshot</param>
    /// <param name="targetSnapshot">The target/comparison snapshot</param>
    /// <returns>A SnapshotDiff object representing all differences</returns>
    public SnapshotDiff ComputeDiff(DeploymentSnapshot baseSnapshot, DeploymentSnapshot targetSnapshot)
    {
        var diff = new SnapshotDiff
        {
            Kind = SnapshotDiff.DeploymentDiffKind,
            BaseSnapshot = new SnapshotReference
            {
                Source = baseSnapshot.Source,
                GeneratedAt = baseSnapshot.GeneratedAt
            },
            TargetSnapshot = new SnapshotReference
            {
                Source = targetSnapshot.Source,
                GeneratedAt = targetSnapshot.GeneratedAt
            },
            ComparedAt = DateTimeOffset.UtcNow,
            Environments = CompareEnvironments(baseSnapshot.Environments, targetSnapshot.Environments)
        };

        return diff;
    }

    /// <summary>
    /// Compares two OpenAPI snapshots and returns a comprehensive diff.
    /// </summary>
    /// <param name="baseSnapshot">The baseline/original snapshot</param>
    /// <param name="targetSnapshot">The target/comparison snapshot</param>
    /// <returns>A SnapshotDiff object representing all differences</returns>
    public SnapshotDiff ComputeOpenApiDiff(OpenApiSnapshot baseSnapshot, OpenApiSnapshot targetSnapshot)
    {
        var urlChanged = baseSnapshot.OpenApiUrl != targetSnapshot.OpenApiUrl;
        var specChanged = !AreJsonNodesEqual(baseSnapshot.OpenApiDocument, targetSnapshot.OpenApiDocument);
        var openApiDiff = specChanged ? ComputeOpenApiSummary(baseSnapshot.OpenApiDocument, targetSnapshot.OpenApiDocument) : null;

        var diff = new SnapshotDiff
        {
            Kind = SnapshotDiff.OpenApiDiffKind,
            BaseSnapshot = new SnapshotReference
            {
                Source = $"OpenAPI: {baseSnapshot.ServiceId}",
                GeneratedAt = baseSnapshot.GeneratedAt
            },
            TargetSnapshot = new SnapshotReference
            {
                Source = $"OpenAPI: {targetSnapshot.ServiceId}",
                GeneratedAt = targetSnapshot.GeneratedAt
            },
            ComparedAt = DateTimeOffset.UtcNow,
            ServiceId = baseSnapshot.ServiceId,
            EnvironmentId = baseSnapshot.EnvironmentId,
            OpenApiUrlChanged = urlChanged,
            BaseOpenApiUrl = baseSnapshot.OpenApiUrl,
            TargetOpenApiUrl = targetSnapshot.OpenApiUrl,
            OpenApiSpecChanged = specChanged,
            OpenApiDiff = openApiDiff
        };

        return diff;
    }

    private List<EnvironmentDiff> CompareEnvironments(
        List<DeploymentSnapshotEnvironment> baseEnvs,
        List<DeploymentSnapshotEnvironment> targetEnvs)
    {
        var result = new List<EnvironmentDiff>();
        var baseEnvDict = baseEnvs.ToDictionary(e => e.EnvironmentId);
        var targetEnvDict = targetEnvs.ToDictionary(e => e.EnvironmentId);

        var allEnvIds = baseEnvDict.Keys.Union(targetEnvDict.Keys).ToList();

        foreach (var envId in allEnvIds)
        {
            var baseEnv = baseEnvDict.GetValueOrDefault(envId);
            var targetEnv = targetEnvDict.GetValueOrDefault(envId);

            var envDiff = new EnvironmentDiff
            {
                EnvironmentId = envId,
                Status = DetermineStatus(baseEnv, targetEnv),
                Services = CompareServices(
                    baseEnv?.Services ?? [],
                    targetEnv?.Services ?? [])
            };

            result.Add(envDiff);
        }

        return result;
    }

    private List<ServiceDiff> CompareServices(
        List<DeploymentSnapshotService> baseServices,
        List<DeploymentSnapshotService> targetServices)
    {
        var result = new List<ServiceDiff>();
        
        // Group by serviceId and handle duplicates by using the first occurrence
        var baseServiceDict = baseServices
            .GroupBy(s => s.ServiceId)
            .ToDictionary(g => g.Key, g => g.First());
        
        var targetServiceDict = targetServices
            .GroupBy(s => s.ServiceId)
            .ToDictionary(g => g.Key, g => g.First());

        var allServiceIds = baseServiceDict.Keys.Union(targetServiceDict.Keys).ToList();

        foreach (var serviceId in allServiceIds)
        {
            var baseService = baseServiceDict.GetValueOrDefault(serviceId);
            var targetService = targetServiceDict.GetValueOrDefault(serviceId);

            var serviceDiff = new ServiceDiff
            {
                ServiceId = serviceId,
                Status = DetermineServiceStatus(baseService, targetService),
                BaseVersion = baseService?.Version,
                TargetVersion = targetService?.Version,
                VersionChanged = baseService?.Version != targetService?.Version,
                DeployedAtChanged = baseService?.DeployedAt != targetService?.DeployedAt,
                BaseDeployedAt = baseService?.DeployedAt,
                TargetDeployedAt = targetService?.DeployedAt,
                DeployedByChanged = !AreActorsEqual(baseService?.DeployedBy, targetService?.DeployedBy),
                BaseDeployedBy = baseService?.DeployedBy,
                TargetDeployedBy = targetService?.DeployedBy,
                EvidenceChanged = !AreEvidencesEqual(baseService?.Evidence, targetService?.Evidence)
            };

            result.Add(serviceDiff);
        }

        return result;
    }

    private DiffStatus DetermineStatus(
        DeploymentSnapshotEnvironment? baseItem,
        DeploymentSnapshotEnvironment? targetItem)
    {
        if (baseItem == null && targetItem != null)
            return DiffStatus.Added;
        if (baseItem != null && targetItem == null)
            return DiffStatus.Removed;
        if (baseItem != null && targetItem != null)
        {
            // Check if any services changed
            var serviceDiffs = CompareServices(baseItem.Services, targetItem.Services);
            var hasChanges = serviceDiffs.Any(s => s.Status != DiffStatus.Unchanged);
            return hasChanges ? DiffStatus.Modified : DiffStatus.Unchanged;
        }
        return DiffStatus.Unchanged;
    }

    private DiffStatus DetermineServiceStatus(
        DeploymentSnapshotService? baseService,
        DeploymentSnapshotService? targetService)
    {
        if (baseService == null && targetService != null)
            return DiffStatus.Added;
        if (baseService != null && targetService == null)
            return DiffStatus.Removed;
        if (baseService != null && targetService != null)
        {
            // Check for any meaningful changes
            bool hasChanges = baseService.Version != targetService.Version ||
                            baseService.DeployedAt != targetService.DeployedAt ||
                            !AreActorsEqual(baseService.DeployedBy, targetService.DeployedBy) ||
                            !AreEvidencesEqual(baseService.Evidence, targetService.Evidence);

            return hasChanges ? DiffStatus.Modified : DiffStatus.Unchanged;
        }
        return DiffStatus.Unchanged;
    }

    private bool AreActorsEqual(DeploymentSnapshotActor? a, DeploymentSnapshotActor? b)
    {
        if (a == null && b == null) return true;
        if (a == null || b == null) return false;

        return a.Type == b.Type &&
               a.Id == b.Id &&
               a.DisplayName == b.DisplayName;
    }

    private bool AreEvidencesEqual(DeploymentSnapshotEvidence? a, DeploymentSnapshotEvidence? b)
    {
        if (a == null && b == null) return true;
        if (a == null || b == null) return false;

        return a.BuildUrl == b.BuildUrl &&
               a.JobName == b.JobName &&
               a.BuildNumber == b.BuildNumber &&
               a.Commit == b.Commit &&
               AreJsonNodesEqual(a.Parameters, b.Parameters);
    }

    private bool AreJsonNodesEqual(System.Text.Json.Nodes.JsonNode? a, System.Text.Json.Nodes.JsonNode? b)
    {
        if (a == null && b == null) return true;
        if (a == null || b == null) return false;

        // Simple comparison using JSON string representation
        return a.ToJsonString() == b.ToJsonString();
    }

    private OpenApiDiffSummary ComputeOpenApiSummary(JsonNode baseDoc, JsonNode targetDoc)
    {
        var baseObj = baseDoc.AsObject();
        var targetObj = targetDoc.AsObject();

        // Extract versions
        var baseVersion = baseObj.TryGetPropertyValue("info", out var baseInfo) && 
                         baseInfo is JsonObject baseInfoObj &&
                         baseInfoObj.TryGetPropertyValue("version", out var baseVer) 
                         ? baseVer?.GetValue<string>() : null;
        
        var targetVersion = targetObj.TryGetPropertyValue("info", out var targetInfo) && 
                           targetInfo is JsonObject targetInfoObj &&
                           targetInfoObj.TryGetPropertyValue("version", out var targetVer) 
                           ? targetVer?.GetValue<string>() : null;

        // Extract titles
        var baseTitle = baseObj.TryGetPropertyValue("info", out var baseInfo2) && 
                       baseInfo2 is JsonObject baseInfoObj2 &&
                       baseInfoObj2.TryGetPropertyValue("title", out var baseT) 
                       ? baseT?.GetValue<string>() : null;
        
        var targetTitle = targetObj.TryGetPropertyValue("info", out var targetInfo2) && 
                         targetInfo2 is JsonObject targetInfoObj2 &&
                         targetInfoObj2.TryGetPropertyValue("title", out var targetT) 
                         ? targetT?.GetValue<string>() : null;

        // Compare paths
        var basePaths = baseObj.TryGetPropertyValue("paths", out var bp) && bp is JsonObject bpObj 
                       ? bpObj.Select(kvp => kvp.Key).ToHashSet() 
                       : [];
        
        var targetPaths = targetObj.TryGetPropertyValue("paths", out var tp) && tp is JsonObject tpObj 
                         ? tpObj.Select(kvp => kvp.Key).ToHashSet() 
                         : [];

        var pathsAdded = targetPaths.Except(basePaths).Count();
        var pathsRemoved = basePaths.Except(targetPaths).Count();
        var commonPaths = basePaths.Intersect(targetPaths);

        // Check for modified paths
        var pathsModified = 0;
        if (baseObj.TryGetPropertyValue("paths", out var bpaths) && bpaths is JsonObject bpathsObj &&
            targetObj.TryGetPropertyValue("paths", out var tpaths) && tpaths is JsonObject tpathsObj)
        {
            foreach (var path in commonPaths)
            {
                if (bpathsObj.TryGetPropertyValue(path, out var bpathNode) &&
                    tpathsObj.TryGetPropertyValue(path, out var tpathNode))
                {
                    if (bpathNode?.ToJsonString() != tpathNode?.ToJsonString())
                    {
                        pathsModified++;
                    }
                }
            }
        }

        return new OpenApiDiffSummary
        {
            PathsAdded = pathsAdded,
            PathsRemoved = pathsRemoved,
            PathsModified = pathsModified,
            VersionChanged = baseVersion != targetVersion,
            BaseVersion = baseVersion,
            TargetVersion = targetVersion,
            TitleChanged = baseTitle != targetTitle,
            BaseTitle = baseTitle,
            TargetTitle = targetTitle
        };
    }
}
