using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Services;

namespace TsundereRoute.UI.Core.Diagnostics;

public sealed record DiagnosticsSources
{
    public required string AppVersion { get; init; }

    /// <summary>The user's settings folder: config, ui-state and a development backend's log.</summary>
    public required string UserDataDirectory { get; init; }

    /// <summary>The service's log folder, readable by signed-in users.</summary>
    public required string ServiceLogDirectory { get; init; }

    public required string UserName { get; init; }
    public required string MachineName { get; init; }
    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.UtcNow;

    /// <summary>%ProgramData%\TsundereRoute\logs, where the service writes its logs.</summary>
    public static string DefaultServiceLogDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "TsundereRoute",
        "logs");

    public static DiagnosticsSources ForCurrentUser(string appVersion) => new()
    {
        AppVersion = appVersion,
        UserDataDirectory = RuntimeInfoProvider.GetDefaultDataDirectory(),
        ServiceLogDirectory = DefaultServiceLogDirectory,
        UserName = Environment.UserName,
        MachineName = Environment.MachineName
    };
}

/// <summary>Writes a masked zip with what a bug report needs.</summary>
public sealed partial class DiagnosticsExporter
{
    private static readonly TimeSpan LogAge = TimeSpan.FromDays(7);
    private const long MaxBytesPerLog = 5L * 1024 * 1024;

    private readonly IApiClient _api;
    private readonly IRuntimeInfoProvider _runtime;
    private readonly DiagnosticsSources _sources;

    public DiagnosticsExporter(IApiClient api, IRuntimeInfoProvider runtime, DiagnosticsSources sources)
    {
        _api = api;
        _runtime = runtime;
        _sources = sources;
    }

    // Other users of this PC show up in the service log.
    [GeneratedRegex(@"load settings of ([^:\r\n]+):")]
    private static partial Regex LoggedUserPattern();

    [GeneratedRegex(@"(?i)\bssid(?:\s*[:=]\s*|\s+)'([^'\r\n]{1,32})'")]
    private static partial Regex LoggedSsidPattern();

    public async Task ExportAsync(string zipPath, CancellationToken ct = default)
    {
        DiagnosticsMasker masker = new();
        List<string> problems = new();

        masker.AddUserName(_sources.UserName);
        masker.AddHostName(_sources.MachineName);
        masker.AddToken(_runtime.Current?.Token);

        HealthResponse? health = await TryAsync("/api/health", () => _api.GetHealthAsync(ct), problems);
        SummarySnapshot? summary = await TryAsync("/api/summary", () => _api.GetSummaryAsync(ct), problems);
        IReadOnlyList<AdapterInfo>? adapters = await TryAsync("/api/adapters", () => _api.GetAdaptersAsync(ct), problems);
        EngineStatus? status = await TryAsync("/api/status", () => _api.GetStatusAsync(ct), problems);
        IReadOnlyList<string>? profiles = await TryAsync("/api/wifi/profiles", () => _api.GetWifiProfilesAsync(ct), problems);
        // A token refresh may have happened during the calls above.
        masker.AddToken(_runtime.Current?.Token);

        await Task.Run(() => Write(), ct).ConfigureAwait(false);

        void Write()
        {
            string? config = TryRead(Path.Combine(_sources.UserDataDirectory, "tsundereroute.json"), problems);
            string? uiState = TryRead(Path.Combine(_sources.UserDataDirectory, "ui-state.json"), problems);
            List<(string Entry, string Text)> logs = ReadLogs(problems);

            // Register every name before masking anything, so all files agree.
            masker.AddUserName(health?.ActiveUser);
            foreach (string ssid in ConfiguredSsids(config))
            {
                masker.AddSsid(ssid);
            }

            masker.AddSsid(summary?.ActiveSsid);
            masker.AddSsid(status?.WifiCurrentSsid);
            masker.AddSsid(status?.WifiPreferredSsid);
            foreach (string ssid in (status?.WifiPrioritySsids ?? Array.Empty<string>())
                         .Concat(status?.WifiProfiles ?? Array.Empty<string>())
                         .Concat(profiles ?? Array.Empty<string>()))
            {
                masker.AddSsid(ssid);
            }

            foreach ((_, string text) in logs)
            {
                foreach (Match match in LoggedUserPattern().Matches(text))
                {
                    masker.AddUserName(match.Groups[1].Value);
                }

                foreach (Match match in LoggedSsidPattern().Matches(text))
                {
                    masker.AddSsid(match.Groups[1].Value);
                }
            }

            string partial = zipPath + ".part";
            using (ZipArchive zip = new(new FileStream(partial, FileMode.Create), ZipArchiveMode.Create))
            {
                // Built here from version numbers only; masking would mistake those for addresses.
                Add(zip, "about.txt", About(health));
                AddJson(zip, "api/health.json", health);
                AddJson(zip, "api/summary.json", summary);
                AddJson(zip, "api/adapters.json", adapters);

                if (config is not null)
                {
                    Add(zip, "config/tsundereroute.json", masker.MaskJson(config));
                }

                if (uiState is not null)
                {
                    Add(zip, "config/ui-state.json", masker.MaskJson(uiState));
                }

                foreach ((string entry, string text) in logs)
                {
                    Add(zip, entry, masker.Mask(text));
                }

                if (problems.Count > 0)
                {
                    Add(zip, "problems.txt", masker.Mask(string.Join(Environment.NewLine, problems)));
                }
            }

            File.Move(partial, zipPath, overwrite: true);
        }

        void AddJson<T>(ZipArchive zip, string entry, T? value)
            where T : class
        {
            if (value is not null)
            {
                Add(zip, entry, masker.MaskJson(JsonSerializer.Serialize(value)));
            }
        }
    }

    private static void Add(ZipArchive zip, string entry, string text)
    {
        using StreamWriter writer = new(zip.CreateEntry(entry).Open(), new UTF8Encoding(false));
        writer.Write(text);
    }

    private static async Task<T?> TryAsync<T>(string what, Func<Task<T>> call, List<string> problems)
        where T : class
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            problems.Add($"{what}: {ex.Message}");
            return null;
        }
    }

    private static string? TryRead(string path, List<string> problems)
    {
        try
        {
            return File.Exists(path) ? ReadTail(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problems.Add($"{Path.GetFileName(path)}: {ex.Message}");
            return null;
        }
    }

    // The service keeps its logs open for writing.
    private static string ReadTail(string path)
    {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        bool cut = stream.Length > MaxBytesPerLog;
        if (cut)
        {
            stream.Seek(-MaxBytesPerLog, SeekOrigin.End);
        }

        using StreamReader reader = new(stream);
        if (cut)
        {
            // A half line could leave half an address unmasked.
            reader.ReadLine();
        }

        return reader.ReadToEnd();
    }

    private List<(string Entry, string Text)> ReadLogs(List<string> problems)
    {
        List<(string, string)> logs = new();
        DateTime oldest = (_sources.Now() - LogAge).UtcDateTime;

        foreach ((string folder, string directory) in new[]
                 {
                     ("logs/service", _sources.ServiceLogDirectory),
                     ("logs/user", _sources.UserDataDirectory)
                 })
        {
            try
            {
                if (!Directory.Exists(directory))
                {
                    continue;
                }

                foreach (FileInfo file in new DirectoryInfo(directory).EnumerateFiles()
                             .Where(f => f.Extension is ".log" or ".csv" && f.LastWriteTimeUtc >= oldest)
                             .OrderBy(f => f.Name, StringComparer.Ordinal))
                {
                    if (TryRead(file.FullName, problems) is { } text)
                    {
                        logs.Add(($"{folder}/{file.Name}", text));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problems.Add($"{folder}: {ex.Message}");
            }
        }

        return logs;
    }

    private static IEnumerable<string> ConfiguredSsids(string? config)
    {
        if (config is null)
        {
            return Array.Empty<string>();
        }

        try
        {
            AppConfig? parsed = JsonSerializer.Deserialize<AppConfig>(config);
            return parsed is null
                ? Array.Empty<string>()
                : parsed.WifiPrioritySsids.Concat(parsed.FallbackSsids ?? new List<string>()).ToArray();
        }
        catch (JsonException)
        {
            return Array.Empty<string>();
        }
    }

    private string About(HealthResponse? health) => string.Join(
        Environment.NewLine,
        $"Created (UTC): {_sources.Now().UtcDateTime:u}",
        $"App version: {_sources.AppVersion}",
        $"Backend version: {health?.Version ?? _runtime.Current?.Version ?? "unknown (backend not reachable)"}",
        $"Windows: {WindowsVersion()}",
        $"Architecture: {RuntimeInformation.OSArchitecture}",
        string.Empty);

    private static string WindowsVersion()
    {
        Version os = Environment.OSVersion.Version;
        using RegistryKey? key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        return $"{os.Major}.{os.Minor}.{os.Build}.{key?.GetValue("UBR")} {key?.GetValue("EditionID")} {key?.GetValue("DisplayVersion")}".Trim();
    }
}
