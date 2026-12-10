using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TsundereRoute.UI.Core.Updates;

public interface IUpdateService
{
    /// <summary>The latest final release, or null when none is published.</summary>
    Task<ReleaseInfo?> GetLatestReleaseAsync(CancellationToken ct = default);

    /// <summary>Downloads the installer and its checksum and returns it only if they match.</summary>
    Task<VerifiedInstaller> DownloadAsync(ReleaseInfo release, IProgress<double>? progress = null, CancellationToken ct = default);
}

/// <summary>
/// A downloaded installer that matched its checksum. The file stays open without
/// write or delete sharing until disposed, so it cannot be swapped before it runs.
/// </summary>
public sealed class VerifiedInstaller : IDisposable
{
    private readonly FileStream _lock;

    internal VerifiedInstaller(string path, FileStream fileLock)
    {
        Path = path;
        _lock = fileLock;
    }

    public string Path { get; }

    public void Dispose() => _lock.Dispose();
}

public sealed partial class UpdateService : IUpdateService
{
    public const string LatestReleaseUrl = "https://api.github.com/repos/DarkTama/TsundereRoute/releases/latest";
    public const string ReleasesPageUrl = "https://github.com/DarkTama/TsundereRoute/releases";
    public const string UserAgent = "TsundereRoute-Updater";

    private const string DownloadPathPrefix = "/DarkTama/TsundereRoute/releases/download/";
    private const long MaxInstallerBytes = 512L * 1024 * 1024;
    private const int MaxChecksumBytes = 4 * 1024;
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(20);

    private readonly HttpClient _http;
    private readonly string _downloadDirectory;

    public UpdateService(HttpClient http, string? downloadDirectory = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _downloadDirectory = downloadDirectory
            ?? Path.Combine(Path.GetTempPath(), "TsundereRoute-update");
    }

    [GeneratedRegex(@"^\s*([0-9a-fA-F]{64})[ \t]+\*?(.+?)\s*$")]
    private static partial Regex ChecksumLine();

    public static string SetupFileNameFor(string version) => $"TsundereRoute-Setup-{version}.exe";

    /// <summary>Only release assets of this repository on github.com.</summary>
    public static bool IsAllowedDownloadUrl(string? url) =>
        IsRepositoryUrl(url, DownloadPathPrefix);

    private static bool IsRepositoryUrl(string? url, string pathPrefix) =>
        url is not null &&
        // Encoded dots and slashes could change the path after this check.
        !url.Contains("%2e", StringComparison.OrdinalIgnoreCase) &&
        !url.Contains("%2f", StringComparison.OrdinalIgnoreCase) &&
        !url.Contains('\\') &&
        Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) &&
        uri.Scheme == Uri.UriSchemeHttps &&
        uri.IsDefaultPort &&
        uri.UserInfo.Length == 0 &&
        string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) &&
        uri.AbsolutePath.StartsWith(pathPrefix, StringComparison.Ordinal);

    /// <summary>
    /// Reads GitHub's release JSON. Drafts, prereleases and releases without both
    /// expected assets on an allowed URL give null.
    /// </summary>
    public static ReleaseInfo? ParseRelease(string json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || IsTrue(root, "draft") || IsTrue(root, "prerelease"))
            {
                return null;
            }

            AppVersion? version = AppVersion.TryParse(Text(root, "tag_name"));
            if (version is null || version.Prerelease.Length > 0 ||
                !root.TryGetProperty("assets", out JsonElement assets) || assets.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            string setupName = SetupFileNameFor(version.ToString());
            string? setupUrl = AssetUrl(assets, setupName);
            string? checksumUrl = AssetUrl(assets, setupName + ".sha256");
            if (setupUrl is null || checksumUrl is null)
            {
                return null;
            }

            string? notes = Text(root, "html_url");
            return new ReleaseInfo
            {
                Version = version.ToString(),
                NotesUrl = IsRepositoryUrl(notes, "/DarkTama/TsundereRoute/releases/") ? notes! : ReleasesPageUrl,
                SetupUrl = setupUrl,
                ChecksumUrl = checksumUrl
            };
        }
        catch (JsonException ex)
        {
            throw new UpdateException(UpdateFailure.BadResponse, "The release information is not valid JSON.", ex);
        }

        static bool IsTrue(JsonElement element, string name) =>
            element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.True;

        static string? Text(JsonElement element, string name) =>
            element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;

        static string? AssetUrl(JsonElement assets, string name)
        {
            foreach (JsonElement asset in assets.EnumerateArray())
            {
                if (Text(asset, "name") == name)
                {
                    string? url = Text(asset, "browser_download_url");
                    return IsAllowedDownloadUrl(url) ? url : null;
                }
            }

            return null;
        }
    }

    /// <summary>The checksum for <paramref name="fileName"/> in a "hex  filename" file, or null.</summary>
    public static string? ParseChecksum(string content, string fileName)
    {
        foreach (string line in content.Split('\n'))
        {
            Match match = ChecksumLine().Match(line);
            if (match.Success && string.Equals(match.Groups[2].Value, fileName, StringComparison.OrdinalIgnoreCase))
            {
                return match.Groups[1].Value.ToLowerInvariant();
            }
        }

        return null;
    }

    public async Task<ReleaseInfo?> GetLatestReleaseAsync(CancellationToken ct = default)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(CheckTimeout);
        try
        {
            using HttpResponseMessage response = await SendAsync(LatestReleaseUrl, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }

            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            {
                throw new UpdateException(UpdateFailure.RateLimited, $"GitHub answered {(int)response.StatusCode}.");
            }

            response.EnsureSuccessStatusCode();
            return ParseRelease(await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false));
        }
        catch (Exception ex) when (IsNetworkError(ex, ct))
        {
            throw new UpdateException(UpdateFailure.Network, ex.Message, ex);
        }
    }

    public async Task<VerifiedInstaller> DownloadAsync(
        ReleaseInfo release,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(release);

        // The version names a local file, so it must be a plain release number.
        AppVersion? version = AppVersion.TryParse(release.Version);
        if (version is null || version.ToString() != release.Version ||
            !IsAllowedDownloadUrl(release.SetupUrl) || !IsAllowedDownloadUrl(release.ChecksumUrl))
        {
            throw new UpdateException(UpdateFailure.BadResponse, "The release does not point at an allowed download.");
        }

        string path = Path.Combine(_downloadDirectory, release.SetupFileName);
        try
        {
            Directory.CreateDirectory(_downloadDirectory);

            using MemoryStream checksum = new();
            await FetchAsync(release.ChecksumUrl, checksum, MaxChecksumBytes, null, ct).ConfigureAwait(false);
            string expected = ParseChecksum(
                    System.Text.Encoding.UTF8.GetString(checksum.ToArray()), release.SetupFileName)
                ?? throw new UpdateException(
                    UpdateFailure.ChecksumMismatch, $"No checksum for {release.SetupFileName}.");

            using (FileStream target = new(path, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                await FetchAsync(release.SetupUrl, target, MaxInstallerBytes, progress, ct).ConfigureAwait(false);
            }

            return await VerifyAsync(path, expected, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsNetworkError(ex, ct) || ex is UnauthorizedAccessException)
        {
            throw new UpdateException(UpdateFailure.Network, ex.Message, ex);
        }
    }

    /// <summary>Checks a downloaded file against its SHA-256 and deletes it on mismatch.</summary>
    public static async Task<VerifiedInstaller> VerifyAsync(string path, string expectedSha256, CancellationToken ct = default)
    {
        FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        bool keep = false;
        try
        {
            byte[] hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
            if (!string.Equals(Convert.ToHexString(hash), expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                await stream.DisposeAsync().ConfigureAwait(false);
                File.Delete(path);
                throw new UpdateException(UpdateFailure.ChecksumMismatch, "SHA-256 does not match.");
            }

            keep = true;
            return new VerifiedInstaller(path, stream);
        }
        finally
        {
            if (!keep)
            {
                await stream.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private static bool IsNetworkError(Exception ex, CancellationToken caller) =>
        ex is HttpRequestException or IOException ||
        (ex is OperationCanceledException && !caller.IsCancellationRequested);

    private Task<HttpResponseMessage> SendAsync(string url, CancellationToken ct)
    {
        HttpRequestMessage request = new(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd(UserAgent);
        return _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    private async Task FetchAsync(string url, Stream target, long maxBytes, IProgress<double>? progress, CancellationToken ct)
    {
        using HttpResponseMessage response = await SendAsync(url, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        long? total = response.Content.Headers.ContentLength;
        using Stream source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        byte[] buffer = new byte[81920];
        long done = 0;
        int lastPercent = -1;
        int read;
        while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            done += read;
            if (done > maxBytes)
            {
                throw new UpdateException(UpdateFailure.BadResponse, "The download is larger than expected.");
            }

            await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);

            if (progress is not null && total > 0)
            {
                int percent = (int)Math.Min(100, done * 100 / total.Value);
                if (percent != lastPercent)
                {
                    lastPercent = percent;
                    progress.Report(percent / 100.0);
                }
            }
        }
    }
}
