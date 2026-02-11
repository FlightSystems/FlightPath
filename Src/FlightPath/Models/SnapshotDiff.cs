using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace FlightPath.Models;

#nullable enable

/// <summary>
/// Represents a comprehensive diff between two snapshots (DeploymentSnapshot or OpenApiSnapshot).
/// </summary>
public sealed class SnapshotDiff
{
    public const string ApiVersionValue = "flightplan/observations/v1";
    public const string DeploymentDiffKind = "DeploymentSnapshotDiff";
    public const string OpenApiDiffKind = "OpenApiSnapshotDiff";

    [JsonPropertyName("apiVersion")]
    public string ApiVersion { get; init; } = ApiVersionValue;

    [JsonPropertyName("kind")]
    public string Kind { get; init; } = default!;

    [JsonPropertyName("baseSnapshot")]
    public SnapshotReference BaseSnapshot { get; init; } = default!;

    [JsonPropertyName("targetSnapshot")]
    public SnapshotReference TargetSnapshot { get; init; } = default!;

    [JsonPropertyName("comparedAt")]
    public DateTimeOffset ComparedAt { get; init; }

    // For DeploymentSnapshot diffs
    [JsonPropertyName("environments")]
    public List<EnvironmentDiff>? Environments { get; init; }

    // For OpenApiSnapshot diffs
    [JsonPropertyName("serviceId")]
    public string? ServiceId { get; init; }

    [JsonPropertyName("environmentId")]
    public string? EnvironmentId { get; init; }

    [JsonPropertyName("openApiUrlChanged")]
    public bool? OpenApiUrlChanged { get; init; }

    [JsonPropertyName("baseOpenApiUrl")]
    public string? BaseOpenApiUrl { get; init; }

    [JsonPropertyName("targetOpenApiUrl")]
    public string? TargetOpenApiUrl { get; init; }

    [JsonPropertyName("openApiSpecChanged")]
    public bool? OpenApiSpecChanged { get; init; }

    [JsonPropertyName("openApiDiff")]
    public OpenApiDiffSummary? OpenApiDiff { get; init; }
}

public sealed class SnapshotReference
{
    [JsonPropertyName("source")]
    public string Source { get; init; } = default!;

    [JsonPropertyName("generatedAt")]
    public DateTimeOffset GeneratedAt { get; init; }
}

public sealed class EnvironmentDiff
{
    [JsonPropertyName("environmentId")]
    public string EnvironmentId { get; init; } = default!;

    [JsonPropertyName("status")]
    public DiffStatus Status { get; init; }

    [JsonPropertyName("services")]
    public List<ServiceDiff> Services { get; init; } = [];
}

public sealed class ServiceDiff
{
    [JsonPropertyName("serviceId")]
    public string ServiceId { get; init; } = default!;

    [JsonPropertyName("status")]
    public DiffStatus Status { get; init; }

    [JsonPropertyName("baseVersion")]
    public string? BaseVersion { get; init; }

    [JsonPropertyName("targetVersion")]
    public string? TargetVersion { get; init; }

    [JsonPropertyName("versionChanged")]
    public bool VersionChanged { get; init; }

    [JsonPropertyName("deployedAtChanged")]
    public bool DeployedAtChanged { get; init; }

    [JsonPropertyName("baseDeployedAt")]
    public DateTimeOffset? BaseDeployedAt { get; init; }

    [JsonPropertyName("targetDeployedAt")]
    public DateTimeOffset? TargetDeployedAt { get; init; }

    [JsonPropertyName("deployedByChanged")]
    public bool DeployedByChanged { get; init; }

    [JsonPropertyName("baseDeployedBy")]
    public DeploymentSnapshotActor? BaseDeployedBy { get; init; }

    [JsonPropertyName("targetDeployedBy")]
    public DeploymentSnapshotActor? TargetDeployedBy { get; init; }

    [JsonPropertyName("evidenceChanged")]
    public bool EvidenceChanged { get; init; }
}

public enum DiffStatus
{
    /// <summary>Item exists in both snapshots with no changes</summary>
    [JsonPropertyName("unchanged")]
    Unchanged,

    /// <summary>Item exists in both snapshots but has changes</summary>
    [JsonPropertyName("modified")]
    Modified,

    /// <summary>Item exists only in the base snapshot (removed)</summary>
    [JsonPropertyName("removed")]
    Removed,

    /// <summary>Item exists only in the target snapshot (added)</summary>
    [JsonPropertyName("added")]
    Added
}

/// <summary>
/// Summary of OpenAPI specification differences
/// </summary>
public sealed class OpenApiDiffSummary
{
    [JsonPropertyName("pathsAdded")]
    public int PathsAdded { get; init; }

    [JsonPropertyName("pathsRemoved")]
    public int PathsRemoved { get; init; }

    [JsonPropertyName("pathsModified")]
    public int PathsModified { get; init; }

    [JsonPropertyName("versionChanged")]
    public bool VersionChanged { get; init; }

    [JsonPropertyName("baseVersion")]
    public string? BaseVersion { get; init; }

    [JsonPropertyName("targetVersion")]
    public string? TargetVersion { get; init; }

    [JsonPropertyName("titleChanged")]
    public bool TitleChanged { get; init; }

    [JsonPropertyName("baseTitle")]
    public string? BaseTitle { get; init; }

    [JsonPropertyName("targetTitle")]
    public string? TargetTitle { get; init; }

    [JsonPropertyName("detailedChanges")]
    public JsonNode? DetailedChanges { get; init; }
}
