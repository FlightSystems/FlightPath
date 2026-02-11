using System.CommandLine;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using FlightPath.Models;
using FlightPlan;

namespace FlightPath;

internal static class SnapshotMachineCommand
{
    internal static void Configure(Command snapshotMachineCmd)
    {
        var environmentIdOpt = new Option<string>(
            name: "--environment-id",
            getDefaultValue: () => $"machine://{Environment.MachineName}",
            description: "Environment id to write into the snapshot")
        {
            IsRequired = false
        };

        var sourceOpt = new Option<string>(
            name: "--source",
            getDefaultValue: () => "machine",
            description: "Snapshot source label")
        {
            IsRequired = false
        };

        var timeoutSecondsOpt = new Option<int>(
            name: "--timeout-seconds",
            getDefaultValue: () => 5,
            description: "Timeout (seconds) for version commands")
        {
            IsRequired = false
        };

        var includeRegexOpt = new Option<string?>(
            name: "--include-regex",
            description: "Only include services whose id matches this regex")
        {
            IsRequired = false
        };

        var excludeRegexOpt = new Option<string?>(
            name: "--exclude-regex",
            description: "Exclude services whose id matches this regex")
        {
            IsRequired = false
        };

        var maxServicesOpt = new Option<int>(
            name: "--max-services",
            getDefaultValue: () => 300,
            description: "Maximum number of services to snapshot (after filtering)")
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

        snapshotMachineCmd.AddOption(environmentIdOpt);
        snapshotMachineCmd.AddOption(sourceOpt);
        snapshotMachineCmd.AddOption(timeoutSecondsOpt);
        snapshotMachineCmd.AddOption(includeRegexOpt);
        snapshotMachineCmd.AddOption(excludeRegexOpt);
        snapshotMachineCmd.AddOption(maxServicesOpt);
        snapshotMachineCmd.AddOption(outputOpt);
        snapshotMachineCmd.AddOption(overwriteOpt);

        snapshotMachineCmd.SetHandler((string environmentId, string source, int timeoutSeconds, string? includeRegex, string? excludeRegex, int maxServices, FileInfo output, bool overwrite) =>
        {
            try
            {
                if (timeoutSeconds < 1)
                    timeoutSeconds = 1;

                if (maxServices < 1)
                    maxServices = 1;

                Regex? include = null;
                Regex? exclude = null;
                if (!string.IsNullOrWhiteSpace(includeRegex))
                    include = new Regex(includeRegex, RegexOptions.Compiled);
                if (!string.IsNullOrWhiteSpace(excludeRegex))
                    exclude = new Regex(excludeRegex, RegexOptions.Compiled);

                var discovered = EnumerateInstalledServices(timeoutSeconds)
                    .Where(s => !string.IsNullOrWhiteSpace(s.ServiceId))
                    .Where(s => include is null || include.IsMatch(s.ServiceId))
                    .Where(s => exclude is null || !exclude.IsMatch(s.ServiceId))
                    .Take(maxServices)
                    .ToList();

                if (discovered.Count == 0)
                {
                    Console.Error.WriteLine("error: No services discovered (or all were filtered out).");
                    Environment.Exit(1);
                }

                var services = new List<DeploymentSnapshotService>();
                var now = DateTimeOffset.UtcNow;

                foreach (var svc in discovered)
                {
                    var (version, deployedAt) = ReadVersionForDiscoveredService(svc, timeoutSeconds);

                    services.Add(new DeploymentSnapshotService
                    {
                        ServiceId = svc.ServiceId,
                        ServiceKey = svc.ServiceId,
                        Description = svc.ServiceId,
                        Version = version,
                        DeployedAt = deployedAt,
                        DeployedBy = null,
                        DeployedTo =
                        [
                            new DeploymentTarget
                            {
                                Type = "machine",
                                Kind = "machine",
                                Id = environmentId,
                                Name = Environment.MachineName
                            }
                        ]
                    });
                }

                var snapshot = new DeploymentSnapshot
                {
                    GeneratedAt = now,
                    Source = source,
                    Environments =
                    [
                        new DeploymentSnapshotEnvironment
                        {
                            EnvironmentId = environmentId,
                            Description = Environment.MachineName,
                            Services = services
                        }
                    ]
                };

                var json = JsonSerializer.Serialize(snapshot, CreateSnapshotJsonOptions());

                CliHelpers.WriteOutputTextFile(output, json, overwrite);
                Console.WriteLine($"✔ Deployment snapshot written to {output.FullName}.");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"error: Failed to generate machine snapshot: {ex.Message}");
                Environment.Exit(1);
            }
        }, environmentIdOpt, sourceOpt, timeoutSecondsOpt, includeRegexOpt, excludeRegexOpt, maxServicesOpt, outputOpt, overwriteOpt);
    }

    private static (string version, DateTimeOffset? deployedAt) ReadVersionForDiscoveredService(DiscoveredService svc, int timeoutSeconds)
    {
        if (string.IsNullOrWhiteSpace(svc.ExecutableOrCommand))
            return ("unknown", null);

        var version = ReadVersionFromExecutableOrCommandHeuristic(svc.ExecutableOrCommand, timeoutSeconds);
        var deployedAt = TryInferDeployedAtUtc(svc.ExecutableOrCommand);
        return (version, deployedAt);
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

    private static DateTimeOffset? TryInferDeployedAtUtc(string executableOrCommand)
    {
        var exe = Environment.ExpandEnvironmentVariables(executableOrCommand).Trim();
        if (string.IsNullOrWhiteSpace(exe))
            return null;

        // Only attempt file timestamps for path-like values.
        var looksLikePath = exe.Contains(Path.DirectorySeparatorChar) || exe.Contains(Path.AltDirectorySeparatorChar) || Path.IsPathRooted(exe);
        if (!looksLikePath)
            return null;

        try
        {
            if (!File.Exists(exe))
                return null;
            var ts = File.GetLastWriteTimeUtc(exe);
            if (ts == default)
                return null;
            return new DateTimeOffset(ts, TimeSpan.Zero);
        }
        catch
        {
            return null;
        }
    }

    private static string ReadVersionFromExecutableOrCommandHeuristic(string executableOrCommand, int timeoutSeconds)
    {
        var exe = Environment.ExpandEnvironmentVariables(executableOrCommand).Trim();
        if (string.IsNullOrWhiteSpace(exe))
            return "unknown";

        // If it looks like a path, validate it exists.
        var looksLikePath = exe.Contains(Path.DirectorySeparatorChar) || exe.Contains(Path.AltDirectorySeparatorChar) || Path.IsPathRooted(exe);
        if (looksLikePath && !File.Exists(exe))
            throw new FileNotFoundException($"Executable not found: {exe}", exe);

        // If we're on Windows and the file has version metadata, use that first.
        if (OperatingSystem.IsWindows() && looksLikePath && File.Exists(exe))
        {
            var vi = FileVersionInfo.GetVersionInfo(exe);
            var v = vi.ProductVersion;
            if (string.IsNullOrWhiteSpace(v))
                v = vi.FileVersion;
            if (!string.IsNullOrWhiteSpace(v))
                return ExtractHeuristicVersion(v);
        }

        // macOS: if the executable is inside an app bundle, read Info.plist for bundle version.
        if (OperatingSystem.IsMacOS() && looksLikePath && File.Exists(exe))
        {
            var bundleVersion = TryReadMacAppBundleVersion(exe, timeoutSeconds);
            if (!string.IsNullOrWhiteSpace(bundleVersion))
                return ExtractHeuristicVersion(bundleVersion);
        }

        foreach (var args in (List<string[]>)[
                     ["--version"],
                     ["-v"],
                     ["version"],
                     ["-V"],
                 ])
        {
            try
            {
                var output = RunAndCaptureStdout(exe, args.ToList(), timeoutSeconds);
                return ExtractHeuristicVersion(output);
            }
            catch
            {
                // ignore and try next
            }
        }

        return "unknown";
    }

    private static string? TryReadMacAppBundleVersion(string executablePath, int timeoutSeconds)
    {
        // Typical: /Something/Foo.app/Contents/MacOS/Foo
        var marker = ".app/Contents/";
        var idx = executablePath.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
            return null;

        var appRoot = executablePath.Substring(0, idx + 4); // include ".app"
        var plist = Path.Combine(appRoot, "Contents", "Info.plist");
        if (!File.Exists(plist))
            return null;

        // Prefer CFBundleShortVersionString, fallback CFBundleVersion.
        try
        {
            var v = RunAndCaptureStdout("plutil", ["-extract", "CFBundleShortVersionString", "raw", "-o", "-", plist], timeoutSeconds);
            if (!string.IsNullOrWhiteSpace(v))
                return v;
        }
        catch
        {
            // ignore
        }

        try
        {
            var v = RunAndCaptureStdout("plutil", ["-extract", "CFBundleVersion", "raw", "-o", "-", plist], timeoutSeconds);
            if (!string.IsNullOrWhiteSpace(v))
                return v;
        }
        catch
        {
            // ignore
        }

        return null;
    }

    [SupportedOSPlatform("windows")]
    private static string ResolveExecutableFromWindowsService(string windowsServiceName)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("windowsServiceName resolution is only supported on Windows.");

        var serviceName = windowsServiceName.Trim();
        if (string.IsNullOrWhiteSpace(serviceName))
            throw new InvalidOperationException("windowsServiceName must be non-empty.");

        // Prefer registry ImagePath to avoid needing elevated/WMI.
        // HKLM\SYSTEM\CurrentControlSet\Services\<name>\ImagePath
        using var key = Registry.LocalMachine.OpenSubKey($"SYSTEM\\CurrentControlSet\\Services\\{serviceName}");
        var imagePath = key?.GetValue("ImagePath") as string;

        if (string.IsNullOrWhiteSpace(imagePath))
            throw new InvalidOperationException($"Could not find ImagePath for Windows service '{serviceName}'.");

        imagePath = Environment.ExpandEnvironmentVariables(imagePath).Trim();
        var exe = ExtractFirstCommandToken(imagePath);
        if (string.IsNullOrWhiteSpace(exe))
            throw new InvalidOperationException($"Could not parse ImagePath for Windows service '{serviceName}': {imagePath}");

        return exe;
    }

    private static string ResolveExecutableFromSystemdUnit(string systemdUnit, int timeoutSeconds)
    {
        var unit = systemdUnit.Trim();
        if (string.IsNullOrWhiteSpace(unit))
            throw new InvalidOperationException("systemdUnit must be non-empty.");

        // Get ExecStart value; examples can include multiple commands separated by ';'.
        var execStart = RunAndCaptureStdout("systemctl", ["show", "--no-page", "--property=ExecStart", "--value", unit], timeoutSeconds);
        if (string.IsNullOrWhiteSpace(execStart))
            throw new InvalidOperationException($"systemctl returned empty ExecStart for unit '{unit}'.");

        // Take the first command segment if multiple are present.
        var firstSegment = execStart.Split(';', 2, StringSplitOptions.TrimEntries)[0];

        // systemd can prefix '-' to ignore failures; '@' indicates argv0 override.
        firstSegment = firstSegment.TrimStart().TrimStart('-').TrimStart('@').TrimStart();

        var exe = ExtractFirstCommandToken(firstSegment);
        if (string.IsNullOrWhiteSpace(exe))
            throw new InvalidOperationException($"Could not parse ExecStart for unit '{unit}': {execStart}");

        return exe;
    }

    private static string ExtractFirstCommandToken(string commandLine)
    {
        var text = (commandLine ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        // Common case: quoted executable path
        if (text.StartsWith('"'))
        {
            var end = text.IndexOf('"', 1);
            if (end > 1)
                return text.Substring(1, end - 1);
        }

        if (text.StartsWith('\''))
        {
            var end = text.IndexOf('\'', 1);
            if (end > 1)
                return text.Substring(1, end - 1);
        }

        // Otherwise, take up to first whitespace.
        var parts = text.Split((char[])[ ' ', '\t' ], 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length > 0 ? parts[0] : string.Empty;
    }

    private static string RunAndCaptureStdout(string command, List<string>? args, int timeoutSeconds)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = command,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };

        if (args is { Count: > 0 })
        {
            foreach (var a in args)
                startInfo.ArgumentList.Add(a);
        }

        using var proc = new Process { StartInfo = startInfo };
        proc.Start();

        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();

        if (!proc.WaitForExit(timeoutSeconds * 1000))
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
            throw new TimeoutException($"Command timed out after {timeoutSeconds}s: {command}");
        }

        if (proc.ExitCode != 0)
        {
            var msg = stderr;
            if (string.IsNullOrWhiteSpace(msg))
                msg = stdout;
            throw new InvalidOperationException($"Command failed (exit {proc.ExitCode}): {command}. Output: {msg}".Trim());
        }

        var firstLine = stdout
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault();

        if (string.IsNullOrWhiteSpace(firstLine))
            throw new InvalidOperationException($"Command returned no output: {command}");

        return firstLine;
    }

    private static string ExtractHeuristicVersion(string text)
    {
        var trimmed = (text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            return "unknown";

        var m = Regex.Match(trimmed, @"(?i)\b(\d+\.\d+(?:\.\d+){0,2}(?:[-+][0-9a-z\.\-]+)?)\b");
        if (m.Success)
            return m.Groups[1].Value;

        return trimmed;
    }

    private static IEnumerable<DiscoveredService> EnumerateInstalledServices(int timeoutSeconds)
    {
        if (OperatingSystem.IsWindows())
        {
            foreach (var svc in EnumerateWindowsServices())
                yield return svc;
            yield break;
        }

        if (OperatingSystem.IsLinux())
        {
            foreach (var svc in EnumerateSystemdServices(timeoutSeconds))
                yield return svc;
            yield break;
        }

        foreach (var svc in EnumerateLaunchdServices(timeoutSeconds))
            yield return svc;
    }

    private static IEnumerable<DiscoveredService> EnumerateLaunchdServices(int timeoutSeconds)
    {
        string output;
        try
        {
            output = RunAndCaptureAllStdout("launchctl", ["list"], timeoutSeconds);
        }
        catch
        {
            yield break;
        }

        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length <= 1)
            yield break;

        foreach (var line in lines.Skip(1))
        {
            var parts = line.Split('\t', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length < 3)
                continue;

            var label = parts[^1];
            if (string.IsNullOrWhiteSpace(label))
                continue;

            var serviceId = $"machine://services/{label}";
            var exe = TryResolveExecutableFromLaunchdLabel(label, timeoutSeconds);
            yield return new DiscoveredService { ServiceId = serviceId, ExecutableOrCommand = exe };
        }
    }

    private static string? TryResolveExecutableFromLaunchdLabel(string label, int timeoutSeconds)
    {
        var targets = new List<string> { $"system/{label}" };
        var uid = TryGetCurrentUid(timeoutSeconds);
        if (!string.IsNullOrWhiteSpace(uid))
            targets.Add($"gui/{uid}/{label}");

        foreach (var target in targets)
        {
            try
            {
                var txt = RunAndCaptureAllStdout("launchctl", ["print", target], timeoutSeconds);
                var m1 = Regex.Match(txt, @"(?m)^\s*program\s*=\s*(.+)$");
                if (m1.Success)
                    return m1.Groups[1].Value.Trim().Trim('"');

                var m2 = Regex.Match(txt, @"(?m)^\s*0\s*=\s*(.+)$");
                if (m2.Success)
                    return m2.Groups[1].Value.Trim().Trim('"');
            }
            catch
            {
                // ignore
            }
        }

        return null;
    }

    private static string? TryGetCurrentUid(int timeoutSeconds)
    {
        try
        {
            var uid = RunAndCaptureStdout("id", ["-u"], timeoutSeconds);
            return uid.Trim();
        }
        catch
        {
            return null;
        }
    }

    private static IEnumerable<DiscoveredService> EnumerateSystemdServices(int timeoutSeconds)
    {
        string output;
        try
        {
            output = RunAndCaptureAllStdout("systemctl", ["list-unit-files", "--type=service", "--no-page", "--no-legend"], timeoutSeconds);
        }
        catch
        {
            yield break;
        }

        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length < 1)
                continue;

            var unit = parts[0];
            if (!unit.EndsWith(".service", StringComparison.OrdinalIgnoreCase))
                continue;

            var serviceId = $"machine://services/{unit}";

            string? exe = null;
            try { exe = ResolveExecutableFromSystemdUnit(unit, timeoutSeconds); } catch { /* ignore */ }

            yield return new DiscoveredService { ServiceId = serviceId, ExecutableOrCommand = exe };
        }
    }

    [SupportedOSPlatform("windows")]
    private static IEnumerable<DiscoveredService> EnumerateWindowsServices()
    {
        if (!OperatingSystem.IsWindows())
            yield break;

        using var baseKey = Registry.LocalMachine.OpenSubKey("SYSTEM\\CurrentControlSet\\Services");
        if (baseKey is null)
            yield break;

        foreach (var name in baseKey.GetSubKeyNames())
        {
            var serviceId = $"machine://services/{name}";
            string? exe = null;
            try { exe = ResolveExecutableFromWindowsService(name); } catch { /* ignore */ }
            yield return new DiscoveredService { ServiceId = serviceId, ExecutableOrCommand = exe };
        }
    }

    private static string RunAndCaptureAllStdout(string command, List<string>? args, int timeoutSeconds)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = command,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };

        if (args is { Count: > 0 })
        {
            foreach (var a in args)
                startInfo.ArgumentList.Add(a);
        }

        using var proc = new Process { StartInfo = startInfo };
        proc.Start();

        var stdout = proc.StandardOutput.ReadToEnd();
        _ = proc.StandardError.ReadToEnd();

        if (!proc.WaitForExit(timeoutSeconds * 1000))
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
            throw new TimeoutException($"Command timed out after {timeoutSeconds}s: {command}");
        }

        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"Command failed (exit {proc.ExitCode}): {command}");

        return stdout;
    }

    private sealed class DiscoveredService
    {
        public required string ServiceId { get; init; }
        public string? ExecutableOrCommand { get; init; }
    }
}
