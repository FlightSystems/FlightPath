using System.CommandLine;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using FlightPath.Models;
using FlightPlan;

namespace FlightPath;

internal static class SnapshotGitHubDeploymentsCommand
{
    internal static void Configure(Command snapshotGitHubDeploymentsCmd)
    {
        var apiUrlOpt = new Option<string>(
            name: "--api-url",
            getDefaultValue: () => "https://api.github.com",
            description: "GitHub API base URL (useful for GHES), e.g. https://api.github.com")
        {
            IsRequired = false
        };

        var ownerOpt = new Option<string>(
            name: "--owner",
            description: "GitHub repository owner (org or user)")
        {
            IsRequired = true
        };

        var repoOpt = new Option<string>(
            name: "--repo",
            description: "GitHub repository name")
        {
            IsRequired = true
        };

        var tokenOpt = new Option<string?>(
            name: "--token",
            description: "GitHub token (if omitted, reads env vars GITHUB_TOKEN or GH_TOKEN)")
        {
            IsRequired = false
        };

        var environmentOpt = new Option<string?>(
            name: "--environment",
            description: "Optional environment name filter (matches GitHub Deployment environment)")
        {
            IsRequired = false
        };

        var @refOpt = new Option<string?>(
            name: "--ref",
            description: "Optional ref filter (branch/tag name)")
        {
            IsRequired = false
        };

        var shaOpt = new Option<string?>(
            name: "--sha",
            description: "Optional SHA filter")
        {
            IsRequired = false
        };

        var serviceIdOpt = new Option<string?>(
            name: "--service-id",
            description: "Service id to emit in the snapshot (defaults to github://repos/<owner>/<repo>)")
        {
            IsRequired = false
        };

        var includeStatusesOpt = new Option<bool>(
            name: "--include-statuses",
            getDefaultValue: () => true,
            description: "When true, fetch deployment statuses to infer deployedAt and deployedBy")
        {
            IsRequired = false
        };

        var maxDeploymentsOpt = new Option<int>(
            name: "--max-deployments",
            getDefaultValue: () => 200,
            description: "Maximum number of deployments to fetch (across all pages)")
        {
            IsRequired = false
        };

        var timeoutSecondsOpt = new Option<int>(
            name: "--timeout-seconds",
            getDefaultValue: () => 30,
            description: "Timeout (seconds) for GitHub API calls")
        {
            IsRequired = false
        };

        var sourceOpt = new Option<string>(
            name: "--source",
            getDefaultValue: () => "github",
            description: "Snapshot source label")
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

        snapshotGitHubDeploymentsCmd.AddOption(apiUrlOpt);
        snapshotGitHubDeploymentsCmd.AddOption(ownerOpt);
        snapshotGitHubDeploymentsCmd.AddOption(repoOpt);
        snapshotGitHubDeploymentsCmd.AddOption(tokenOpt);
        snapshotGitHubDeploymentsCmd.AddOption(environmentOpt);
        snapshotGitHubDeploymentsCmd.AddOption(@refOpt);
        snapshotGitHubDeploymentsCmd.AddOption(shaOpt);
        snapshotGitHubDeploymentsCmd.AddOption(serviceIdOpt);
        snapshotGitHubDeploymentsCmd.AddOption(includeStatusesOpt);
        snapshotGitHubDeploymentsCmd.AddOption(maxDeploymentsOpt);
        snapshotGitHubDeploymentsCmd.AddOption(timeoutSecondsOpt);
        snapshotGitHubDeploymentsCmd.AddOption(sourceOpt);
        snapshotGitHubDeploymentsCmd.AddOption(outputOpt);
        snapshotGitHubDeploymentsCmd.AddOption(overwriteOpt);

        snapshotGitHubDeploymentsCmd.SetHandler(async context =>
        {
            try
            {
                var apiUrl = context.ParseResult.GetValueForOption(apiUrlOpt) ?? "https://api.github.com";
                var owner = context.ParseResult.GetValueForOption(ownerOpt) ?? string.Empty;
                var repo = context.ParseResult.GetValueForOption(repoOpt) ?? string.Empty;
                var token = context.ParseResult.GetValueForOption(tokenOpt);
                var environment = context.ParseResult.GetValueForOption(environmentOpt);
                var @ref = context.ParseResult.GetValueForOption(@refOpt);
                var sha = context.ParseResult.GetValueForOption(shaOpt);
                var serviceId = context.ParseResult.GetValueForOption(serviceIdOpt);
                var includeStatuses = context.ParseResult.GetValueForOption(includeStatusesOpt);
                var maxDeployments = context.ParseResult.GetValueForOption(maxDeploymentsOpt);
                var timeoutSeconds = context.ParseResult.GetValueForOption(timeoutSecondsOpt);
                var source = context.ParseResult.GetValueForOption(sourceOpt) ?? "github";
                var output = context.ParseResult.GetValueForOption(outputOpt);
                if (output is null)
                    throw new InvalidOperationException("Missing required option: --out");

                var overwrite = context.ParseResult.GetValueForOption(overwriteOpt);

                if (timeoutSeconds < 1)
                    timeoutSeconds = 1;
                if (maxDeployments < 1)
                    maxDeployments = 1;

                var resolvedToken = token;
                if (string.IsNullOrWhiteSpace(resolvedToken))
                    resolvedToken = Environment.GetEnvironmentVariable("GITHUB_TOKEN");
                if (string.IsNullOrWhiteSpace(resolvedToken))
                    resolvedToken = Environment.GetEnvironmentVariable("GH_TOKEN");

                if (string.IsNullOrWhiteSpace(resolvedToken))
                    throw new InvalidOperationException("Missing GitHub token. Pass --token or set env var GITHUB_TOKEN or GH_TOKEN.");

                var baseApi = NormalizeApiBase(apiUrl);

                var repoOwner = owner.Trim();
                var repoName = repo.Trim();
                if (string.IsNullOrWhiteSpace(repoOwner) || string.IsNullOrWhiteSpace(repoName))
                    throw new InvalidOperationException("--owner and --repo must be non-empty.");

                var serviceIdWasProvided = !string.IsNullOrWhiteSpace(serviceId);
                var defaultServiceId = $"github://repos/{repoOwner}/{repoName}";
                var chosenServiceId = string.IsNullOrWhiteSpace(serviceId) ? defaultServiceId : serviceId.Trim();
                var chosenServiceKey = serviceIdWasProvided ? chosenServiceId : $"{repoOwner}/{repoName}";

                using var http = CreateHttpClient(baseApi, resolvedToken, timeoutSeconds);

                var deployments = await FetchDeploymentsAsync(http, repoOwner, repoName, environment, @ref, sha, maxDeployments);
                if (deployments.Count == 0)
                {
                    Console.Error.WriteLine("error: No deployments found.");
                    Environment.Exit(1);
                }

                var byEnvironment = new Dictionary<string, List<DeploymentSnapshotService>>(StringComparer.Ordinal);

                foreach (var d in deployments)
                {
                    GitHubDeploymentStatus? latestStatus = null;
                    if (includeStatuses)
                    {
                        try
                        {
                            latestStatus = await FetchLatestStatusAsync(http, repoOwner, repoName, d.Id);
                        }
                        catch
                        {
                            // best-effort only
                        }
                    }

                    var envName = string.IsNullOrWhiteSpace(d.Environment)
                        ? (string.IsNullOrWhiteSpace(environment) ? "unknown" : environment.Trim())
                        : d.Environment.Trim();

                    var deployedAt = latestStatus?.CreatedAt ?? d.CreatedAt;

                    var actorLogin = latestStatus?.CreatorLogin ?? d.CreatorLogin;
                    DeploymentSnapshotActor? deployedBy = null;
                    if (!string.IsNullOrWhiteSpace(actorLogin))
                    {
                        deployedBy = new DeploymentSnapshotActor
                        {
                            Type = DeploymentSnapshotActorType.User,
                            Id = $"github://users/{actorLogin}",
                            DisplayName = actorLogin
                        };
                    }

                    var version = ToVersionString(d);

                    var evidence = BuildEvidence(d, envName, latestStatus);

                    var deployedTo = new DeploymentTarget
                    {
                        Type = "github",
                        Kind = "environment",
                        Id = $"github://repos/{repoOwner}/{repoName}/environments/{Uri.EscapeDataString(envName)}",
                        Name = envName
                    };

                    var svc = new DeploymentSnapshotService
                    {
                        ServiceId = chosenServiceId,
                        ServiceKey = chosenServiceKey,
                        Description = chosenServiceId,
                        Version = version,
                        DeployedAt = deployedAt,
                        DeployedBy = deployedBy,
                        DeployedTo = [deployedTo],
                        Evidence = evidence
                    };

                    if (!byEnvironment.TryGetValue(envName, out var list))
                    {
                        list = [];
                        byEnvironment[envName] = list;
                    }

                    list.Add(svc);
                }

                var environmentsOut = new List<DeploymentSnapshotEnvironment>();
                foreach (var kvp in byEnvironment.OrderBy(k => k.Key, StringComparer.Ordinal))
                {
                    kvp.Value.Sort((a, b) =>
                    {
                        // Newest first
                        var at = a.DeployedAt ?? DateTimeOffset.MinValue;
                        var bt = b.DeployedAt ?? DateTimeOffset.MinValue;
                        return bt.CompareTo(at);
                    });

                    environmentsOut.Add(new DeploymentSnapshotEnvironment
                    {
                        EnvironmentId = $"github://repos/{repoOwner}/{repoName}/environments/{Uri.EscapeDataString(kvp.Key)}",
                        Description = kvp.Key,
                        Services = kvp.Value
                    });
                }

                var snapshot = new DeploymentSnapshot
                {
                    GeneratedAt = DateTimeOffset.UtcNow,
                    Source = source,
                    Environments = environmentsOut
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
            catch (HttpRequestException ex)
            {
                Console.Error.WriteLine($"error: GitHub API request failed: {ex.Message}");
                Environment.Exit(1);
            }
            catch (JsonException ex)
            {
                Console.Error.WriteLine($"error: Failed to parse GitHub API response: {ex.Message}");
                Environment.Exit(1);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"error: Failed to generate GitHub deployments snapshot: {ex.Message}");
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

    private static string NormalizeApiBase(string apiUrl)
    {
        var trimmed = (apiUrl ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            return "https://api.github.com";

        return trimmed.TrimEnd('/');
    }

    private static HttpClient CreateHttpClient(string apiBaseUrl, string token, int timeoutSeconds)
    {
        var http = new HttpClient
        {
            BaseAddress = new Uri(apiBaseUrl, UriKind.Absolute),
            Timeout = TimeSpan.FromSeconds(timeoutSeconds)
        };

        http.DefaultRequestHeaders.UserAgent.Clear();
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("FlightPlan.Cli", "1.0"));
        http.DefaultRequestHeaders.Accept.Clear();
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        http.DefaultRequestHeaders.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");

        return http;
    }

    private static async Task<List<GitHubDeployment>> FetchDeploymentsAsync(
        HttpClient http,
        string owner,
        string repo,
        string? environment,
        string? @ref,
        string? sha,
        int maxDeployments)
    {
        var deployments = new List<GitHubDeployment>();

        var url = $"/repos/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(repo)}/deployments?per_page=100";
        if (!string.IsNullOrWhiteSpace(environment))
            url += $"&environment={Uri.EscapeDataString(environment.Trim())}";
        if (!string.IsNullOrWhiteSpace(@ref))
            url += $"&ref={Uri.EscapeDataString(@ref.Trim())}";
        if (!string.IsNullOrWhiteSpace(sha))
            url += $"&sha={Uri.EscapeDataString(sha.Trim())}";

        while (!string.IsNullOrWhiteSpace(url) && deployments.Count < maxDeployments)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            using var resp = await http.SendAsync(req);
            resp.EnsureSuccessStatusCode();

            var content = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(content);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("Unexpected deployments payload (expected JSON array).");

            foreach (var el in doc.RootElement.EnumerateArray())
            {
                var d = ParseDeployment(el);
                deployments.Add(d);
                if (deployments.Count >= maxDeployments)
                    break;
            }

            url = TryGetNextLink(resp.Headers);
        }

        return deployments;
    }

    private static GitHubDeployment ParseDeployment(JsonElement el)
    {
        var id = el.TryGetProperty("id", out var idEl) ? idEl.GetInt64() : 0;
        var sha = el.TryGetProperty("sha", out var shaEl) ? shaEl.GetString() : null;
        var @ref = el.TryGetProperty("ref", out var refEl) ? refEl.GetString() : null;
        var env = el.TryGetProperty("environment", out var envEl) ? envEl.GetString() : null;
        var url = el.TryGetProperty("url", out var urlEl) ? urlEl.GetString() : null;

        DateTimeOffset createdAt = DateTimeOffset.UtcNow;
        if (el.TryGetProperty("created_at", out var createdEl))
        {
            var createdText = createdEl.GetString();
            if (!string.IsNullOrWhiteSpace(createdText) && DateTimeOffset.TryParse(createdText, out var parsed))
                createdAt = parsed;
        }

        string? creatorLogin = null;
        if (el.TryGetProperty("creator", out var creatorEl) && creatorEl.ValueKind == JsonValueKind.Object)
        {
            if (creatorEl.TryGetProperty("login", out var loginEl))
                creatorLogin = loginEl.GetString();
        }

        if (id <= 0)
            throw new InvalidOperationException("Deployment id missing or invalid.");

        return new GitHubDeployment(id, sha, @ref, env, createdAt, creatorLogin, url);
    }

    private static async Task<GitHubDeploymentStatus?> FetchLatestStatusAsync(HttpClient http, string owner, string repo, long deploymentId)
    {
        var url = $"/repos/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(repo)}/deployments/{deploymentId}/statuses?per_page=100";
        using var resp = await http.GetAsync(url);
        resp.EnsureSuccessStatusCode();

        var content = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(content);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return null;

        GitHubDeploymentStatus? latest = null;
        foreach (var el in doc.RootElement.EnumerateArray())
        {
            var st = ParseStatus(el);
            if (latest is null || st.CreatedAt > latest.CreatedAt)
                latest = st;
        }

        return latest;
    }

    private static GitHubDeploymentStatus ParseStatus(JsonElement el)
    {
        DateTimeOffset createdAt = DateTimeOffset.MinValue;
        if (el.TryGetProperty("created_at", out var createdEl))
        {
            var createdText = createdEl.GetString();
            if (!string.IsNullOrWhiteSpace(createdText) && DateTimeOffset.TryParse(createdText, out var parsed))
                createdAt = parsed;
        }

        string? creatorLogin = null;
        if (el.TryGetProperty("creator", out var creatorEl) && creatorEl.ValueKind == JsonValueKind.Object)
        {
            if (creatorEl.TryGetProperty("login", out var loginEl))
                creatorLogin = loginEl.GetString();
        }

        var state = el.TryGetProperty("state", out var stEl) ? stEl.GetString() : null;

        return new GitHubDeploymentStatus(state, createdAt, creatorLogin);
    }

    private static string? TryGetNextLink(HttpResponseHeaders headers)
    {
        if (!headers.TryGetValues("Link", out var values))
            return null;

        foreach (var value in values)
        {
            // Format: <url>; rel="next", <url>; rel="last"
            var parts = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var part in parts)
            {
                if (!part.Contains("rel=\"next\"", StringComparison.OrdinalIgnoreCase))
                    continue;

                var start = part.IndexOf('<');
                var end = part.IndexOf('>');
                if (start >= 0 && end > start)
                {
                    var nextUrl = part.Substring(start + 1, end - start - 1);
                    if (Uri.TryCreate(nextUrl, UriKind.Absolute, out var abs))
                        return abs.PathAndQuery;

                    // Sometimes it's already a relative URL.
                    return nextUrl;
                }
            }
        }

        return null;
    }

    private static string ToVersionString(GitHubDeployment d)
    {
        if (!string.IsNullOrWhiteSpace(d.Sha))
        {
            var sha = d.Sha.Trim();
            return sha.Length <= 7 ? sha : sha[..7];
        }

        if (!string.IsNullOrWhiteSpace(d.Ref))
            return d.Ref.Trim();

        return "unknown";
    }

    private static DeploymentSnapshotEvidence? BuildEvidence(GitHubDeployment d, string envName, GitHubDeploymentStatus? latestStatus)
    {
        var commit = string.IsNullOrWhiteSpace(d.Sha) ? null : d.Sha.Trim();
        var buildUrl = string.IsNullOrWhiteSpace(d.Url) ? null : d.Url.Trim();

        // Capture the query/filter context as traceability evidence.
        var parameters = new JsonObject
        {
            ["environment"] = envName,
            ["ref"] = string.IsNullOrWhiteSpace(d.Ref) ? null : d.Ref.Trim(),
            ["sha"] = commit,
            ["latestStatus"] = string.IsNullOrWhiteSpace(latestStatus?.State) ? null : latestStatus!.State
        };

        return new DeploymentSnapshotEvidence
        {
            BuildUrl = buildUrl,
            Commit = commit,
            Parameters = parameters
        };
    }

    private sealed record GitHubDeployment(long Id, string? Sha, string? Ref, string? Environment, DateTimeOffset CreatedAt, string? CreatorLogin, string? Url);

    private sealed record GitHubDeploymentStatus(string? State, DateTimeOffset CreatedAt, string? CreatorLogin);
}
