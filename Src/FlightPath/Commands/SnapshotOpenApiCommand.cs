using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using FlightPath.Models;
using FlightPlan;

namespace FlightPath;

internal static class SnapshotOpenApiCommand
{
    internal static void Configure(Command snapshotOpenApiCmd)
    {
        var serviceOpt = new Option<string>(
            name: "--service",
            description: "Service identifier for the API")
        {
            IsRequired = true
        };

        var environmentOpt = new Option<string>(
            name: "--env",
            description: "Environment identifier")
        {
            IsRequired = true
        };

        var urlOpt = new Option<string>(
            name: "--url",
            description: "URL to the OpenAPI JSON document")
        {
            IsRequired = true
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

        snapshotOpenApiCmd.AddOption(serviceOpt);
        snapshotOpenApiCmd.AddOption(environmentOpt);
        snapshotOpenApiCmd.AddOption(urlOpt);
        snapshotOpenApiCmd.AddOption(outputOpt);
        snapshotOpenApiCmd.AddOption(overwriteOpt);

        snapshotOpenApiCmd.SetHandler(async context =>
        {
            try
            {
                var serviceId = context.ParseResult.GetValueForOption(serviceOpt);
                var environmentId = context.ParseResult.GetValueForOption(environmentOpt);
                var url = context.ParseResult.GetValueForOption(urlOpt);
                var output = context.ParseResult.GetValueForOption(outputOpt);
                var overwrite = context.ParseResult.GetValueForOption(overwriteOpt);

                if (string.IsNullOrWhiteSpace(serviceId))
                    throw new InvalidOperationException("Missing required option: --service");
                if (string.IsNullOrWhiteSpace(environmentId))
                    throw new InvalidOperationException("Missing required option: --env");
                if (string.IsNullOrWhiteSpace(url))
                    throw new InvalidOperationException("Missing required option: --url");
                if (output is null)
                    throw new InvalidOperationException("Missing required option: --out");

                Console.WriteLine($"Downloading OpenAPI specification from {url}...");

                // Download the OpenAPI JSON
                using var httpClient = new HttpClient();
                httpClient.Timeout = TimeSpan.FromSeconds(30);
                var response = await httpClient.GetAsync(url);
                response.EnsureSuccessStatusCode();

                var openApiJson = await response.Content.ReadAsStringAsync();
                JsonNode? openApiDocument;
                
                try
                {
                    openApiDocument = JsonNode.Parse(openApiJson);
                }
                catch (JsonException ex)
                {
                    throw new InvalidOperationException($"Failed to parse OpenAPI JSON from {url}: {ex.Message}", ex);
                }

                if (openApiDocument is null)
                {
                    throw new InvalidOperationException("Downloaded OpenAPI document is null or empty");
                }

                Console.WriteLine("✔ OpenAPI specification downloaded successfully.");

                // Create the snapshot envelope
                var snapshot = new OpenApiSnapshot
                {
                    GeneratedAt = DateTimeOffset.UtcNow,
                    ServiceId = serviceId,
                    EnvironmentId = environmentId,
                    OpenApiUrl = url,
                    OpenApiDocument = openApiDocument
                };

                var json = JsonSerializer.Serialize(snapshot, CreateSnapshotJsonOptions());

                CliHelpers.WriteOutputTextFile(output, json, overwrite);

                Console.WriteLine($"✔ OpenAPI snapshot written to {output.FullName}.");
            }
            catch (HttpRequestException ex)
            {
                Console.Error.WriteLine($"error: Failed to download OpenAPI specification: {ex.Message}");
                Environment.Exit(1);
            }
            catch (TaskCanceledException)
            {
                Console.Error.WriteLine("error: Request timed out while downloading OpenAPI specification.");
                Environment.Exit(1);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"error: Failed to generate OpenAPI snapshot: {ex.Message}");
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
}
