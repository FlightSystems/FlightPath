using System.Runtime.Serialization;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace FlightPath.Models;

#nullable enable

public sealed class DeploymentSnapshot
{
    public const string ApiVersionValue = "flightplan/observations/v1";
    public const string KindValue = "DeploymentSnapshot";

    [JsonPropertyName("apiVersion")]
    public string ApiVersion { get; init; } = ApiVersionValue;

    [JsonPropertyName("kind")]
    public string Kind { get; init; } = KindValue;

    [JsonPropertyName("generatedAt")]
    public DateTimeOffset GeneratedAt { get; init; }

    [JsonPropertyName("source")]
    public string Source { get; init; } = default!;

    [JsonPropertyName("environments")]
    public List<DeploymentSnapshotEnvironment> Environments { get; init; } = [];
}

public sealed class DeploymentSnapshotEnvironment
{
    [JsonPropertyName("environmentId")]
    public string EnvironmentId { get; init; } = default!;

    [JsonPropertyName("description")]
    public string Description { get; init; } = default!;

    [JsonPropertyName("services")]
    public List<DeploymentSnapshotService> Services { get; init; } = [];
}

public sealed class DeploymentSnapshotService
{
    [JsonPropertyName("serviceId")]
    public string ServiceId { get; init; } = default!;

    // Stable, generator-provided identifier (slug-ish) that can be used for naming services
    // when reverse-engineering a Flight Plan. Optional and best-effort.
    [JsonPropertyName("serviceKey")]
    public string? ServiceKey { get; init; }

    // Human-friendly label for the service/package being deployed.
    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("version")]
    public string Version { get; init; } = default!;

    [JsonPropertyName("deployedAt")]
    public DateTimeOffset? DeployedAt { get; init; }

    [JsonPropertyName("deployedBy")]
    public DeploymentSnapshotActor? DeployedBy { get; init; }

    [JsonPropertyName("deployedTo")]
    public List<DeploymentTarget>? DeployedTo { get; init; }

    [JsonPropertyName("evidence")]
    public DeploymentSnapshotEvidence? Evidence { get; init; }
}

public sealed class DeploymentSnapshotEvidence
{
    [JsonPropertyName("buildUrl")]
    public string? BuildUrl { get; init; }

    [JsonPropertyName("jobName")]
    public string? JobName { get; init; }

    [JsonPropertyName("buildNumber")]
    public int? BuildNumber { get; init; }

    [JsonPropertyName("commit")]
    public string? Commit { get; init; }

    // Arbitrary key/value payload for traceability (pipeline params, filters, etc)
    [JsonPropertyName("parameters")]
    public JsonNode? Parameters { get; init; }
}

public sealed class DeploymentTarget
{
    [JsonPropertyName("type")]
    public string Type { get; init; } = default!;

    [JsonPropertyName("id")]
    public string? Id { get; init; }

    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("cluster")]
    public string? Cluster { get; init; }

    [JsonPropertyName("namespace")]
    public string? Namespace { get; init; }

    [JsonPropertyName("kind")]
    public string? Kind { get; init; }
}

public sealed class DeploymentSnapshotActor
{
    [JsonPropertyName("type")]
    public DeploymentSnapshotActorType Type { get; init; }

    [JsonPropertyName("id")]
    public string Id { get; init; } = default!;

    [JsonPropertyName("displayName")]
    public string? DisplayName { get; init; }
}

public enum DeploymentSnapshotActorType
{
    [EnumMember(Value = "user")]
    User,

    [EnumMember(Value = "system")]
    System,

    [EnumMember(Value = "pipeline")]
    Pipeline
}
