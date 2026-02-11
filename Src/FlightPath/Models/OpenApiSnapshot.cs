using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace FlightPath.Models;

#nullable enable

/// <summary>
/// Represents a snapshot of an OpenAPI specification for a service.
/// </summary>
public sealed class OpenApiSnapshot
{
    public const string ApiVersionValue = "flightplan/observations/v1";
    public const string KindValue = "OpenApiSnapshot";

    [JsonPropertyName("apiVersion")]
    public string ApiVersion { get; init; } = ApiVersionValue;

    [JsonPropertyName("kind")]
    public string Kind { get; init; } = KindValue;

    [JsonPropertyName("generatedAt")]
    public DateTimeOffset GeneratedAt { get; init; }

    [JsonPropertyName("serviceId")]
    public string ServiceId { get; init; } = default!;

    [JsonPropertyName("environmentId")]
    public string EnvironmentId { get; init; } = default!;

    [JsonPropertyName("openApiUrl")]
    public string OpenApiUrl { get; init; } = default!;

    [JsonPropertyName("openApiDocument")]
    public JsonNode OpenApiDocument { get; init; } = default!;
}
