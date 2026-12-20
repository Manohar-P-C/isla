using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ISLA.Core;
using ISLA.Core.Settings;

namespace ISLA.Updates;

/// <summary>
/// Fetches GitHub Release metadata for ISLA and downloads MSI installers only after SHA-256 verification.
/// </summary>
public sealed partial class GitHubReleaseClient : IDisposable
{
    private const int MaxChecksumsBytes = 64 * 1024;
    private const int DownloadBufferSize = 16 * 1024;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(5);
    private static readonly Regex ChecksumLinePattern = ChecksumRegex();

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly Uri _latestReleaseUri;
    private readonly Uri _allReleasesUri;
    private readonly string _releasesPageUrl;
    private readonly string _userAgent;
    private readonly bool _allowLoopbackHttp;

    public GitHubReleaseClient(AppInfo appInfo)
        : this(
            CreateDefaultHttpClient(),
            ownsHttpClient: true,
            (appInfo ?? throw new ArgumentNullException(nameof(appInfo))).LatestReleaseApiUri,
            appInfo.AllReleasesApiUri,
            appInfo.ReleasesPageUrl,
            appInfo.VersionText,
            allowLoopbackHttp: false)
    {
    }

    internal GitHubReleaseClient(
        HttpMessageHandler handler,
        Uri latestReleaseUri,
        string releasesPageUrl,
        string currentVersion,
        bool allowLoopbackHttp = false,
        Uri? allReleasesUri = null)
        : this(
            new HttpClient(handler, disposeHandler: false) { Timeout = DownloadTimeout },
            ownsHttpClient: true,
            latestReleaseUri,
            allReleasesUri ?? DeriveAllReleasesUri(latestReleaseUri),
            releasesPageUrl,
            currentVersion,
            allowLoopbackHttp)
    {
    }

    private GitHubReleaseClient(
        HttpClient httpClient,
        bool ownsHttpClient,
        Uri latestReleaseUri,
        Uri allReleasesUri,
        string releasesPageUrl,
        string currentVersion,
        bool allowLoopbackHttp)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(latestReleaseUri);
        ArgumentNullException.ThrowIfNull(allReleasesUri);
        ArgumentException.ThrowIfNullOrWhiteSpace(releasesPageUrl);

        _httpClient = httpClient;
        _ownsHttpClient = ownsHttpClient;
        _latestReleaseUri = latestReleaseUri;
        _allReleasesUri = allReleasesUri;
        _releasesPageUrl = releasesPageUrl;
        string safeVersion = string.IsNullOrWhiteSpace(currentVersion) ? "0.1.0" : currentVersion.Trim();
        _userAgent = $"ISLA/{safeVersion}";
        _allowLoopbackHttp = allowLoopbackHttp;
    }

    public Task<ReleaseInfo?> FetchLatestReleaseAsync(CancellationToken cancellationToken = default) =>
        FetchLatestReleaseAsync(UpdateChannel.Stable, cancellationToken);

    public async Task<ReleaseInfo?> FetchLatestReleaseAsync(
        UpdateChannel channel,
        CancellationToken cancellationToken = default)
    {
        using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(RequestTimeout);

        Uri requestUri = channel == UpdateChannel.Beta ? _allReleasesUri : _latestReleaseUri;
        using HttpRequestMessage request = new(HttpMethod.Get, requestUri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.UserAgent.ParseAdd(_userAgent);

        using HttpResponseMessage response = await _httpClient
            .SendAsync(request, HttpCompletionOption.ResponseContentRead, timeoutCts.Token)
            .ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"GitHub Releases returned HTTP {(int)response.StatusCode}.");
        }

        string json = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
        return channel == UpdateChannel.Beta
            ? ParseHighestReleaseFromArrayJson(json, _releasesPageUrl, _allowLoopbackHttp, includePreReleases: true)
            : ParseLatestReleaseJson(json, _releasesPageUrl, _allowLoopbackHttp);
    }

    public async Task<string> DownloadVerifiedMsiAsync(
        ReleaseInfo release,
        string stagingDirectory,
        IProgress<UpdateProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(release);
        ArgumentException.ThrowIfNullOrWhiteSpace(stagingDirectory);

        if (!release.SupportsVerifiedMsiUpgrade)
        {
            throw new InvalidOperationException(
                $"Release {release.TagName} does not provide both an .msi installer and SHA256SUMS.txt.");
        }

        string safeFileName = SanitizeMsiFileName(release.MsiAssetName);
        Uri checksumsUri = ValidateDownloadUri(release.ChecksumsDownloadUrl, _allowLoopbackHttp);
        Uri msiUri = ValidateDownloadUri(release.MsiDownloadUrl, _allowLoopbackHttp);

        progress?.Report(new UpdateProgress(0, null, $"Fetching checksums for {release.TagName}..."));
        string checksumsBody = await FetchTextAsync(checksumsUri, MaxChecksumsBytes, cancellationToken).ConfigureAwait(false);
        string expectedSha256 = ParseExpectedSha256(checksumsBody, safeFileName)
            ?? throw new InvalidDataException($"Checksum for {safeFileName} not found in SHA256SUMS.txt.");

        Directory.CreateDirectory(stagingDirectory);
        string targetPath = Path.Combine(stagingDirectory, safeFileName);
        string partPath = targetPath + ".part";
        TryDeleteFile(partPath);

        try
        {
            using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(DownloadTimeout);

            using HttpRequestMessage request = new(HttpMethod.Get, msiUri);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
            request.Headers.UserAgent.ParseAdd(_userAgent);

            using HttpResponseMessage response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException($"Failed to download installer (HTTP {(int)response.StatusCode}).");
            }

            ValidateRedirectedUri(response.RequestMessage?.RequestUri, _allowLoopbackHttp);
            long? totalBytes = response.Content.Headers.ContentLength;

            using IncrementalHash hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long downloaded = 0;
            byte[] buffer = new byte[DownloadBufferSize];

            await using (Stream body = await response.Content.ReadAsStreamAsync(timeoutCts.Token).ConfigureAwait(false))
            await using (FileStream outFile = new(partPath, FileMode.Create, FileAccess.Write, FileShare.None, DownloadBufferSize, useAsync: true))
            {
                int read;
                while ((read = await body.ReadAsync(buffer.AsMemory(0, buffer.Length), timeoutCts.Token).ConfigureAwait(false)) > 0)
                {
                    await outFile.WriteAsync(buffer.AsMemory(0, read), timeoutCts.Token).ConfigureAwait(false);
                    hasher.AppendData(buffer, 0, read);
                    downloaded += read;
                    progress?.Report(new UpdateProgress(downloaded, totalBytes, $"Downloading {safeFileName}..."));
                }
            }

            progress?.Report(new UpdateProgress(downloaded, totalBytes, $"Verifying SHA-256 checksum for {safeFileName}..."));
            string actualSha256 = Convert.ToHexStringLower(hasher.GetHashAndReset());
            byte[] expectedBytes = Encoding.ASCII.GetBytes(expectedSha256);
            byte[] actualBytes = Encoding.ASCII.GetBytes(actualSha256);

            if (!CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes))
            {
                TryDeleteFile(partPath);
                throw new InvalidDataException($"SHA-256 checksum mismatch for {safeFileName}.");
            }

            File.Move(partPath, targetPath, overwrite: true);
            return targetPath;
        }
        catch
        {
            TryDeleteFile(partPath);
            throw;
        }
    }

    public static ReleaseInfo? ParseLatestReleaseJson(
        string json,
        string fallbackReleasesPageUrl,
        bool allowLoopbackHttp = false)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            return ParseReleaseElement(document.RootElement, fallbackReleasesPageUrl, allowLoopbackHttp, includePreReleases: false);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static ReleaseInfo? ParseHighestReleaseFromArrayJson(
        string json,
        string fallbackReleasesPageUrl,
        bool allowLoopbackHttp = false,
        bool includePreReleases = true)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                return ParseReleaseElement(root, fallbackReleasesPageUrl, allowLoopbackHttp, includePreReleases);
            }

            if (root.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            ReleaseInfo? best = null;
            foreach (JsonElement item in root.EnumerateArray())
            {
                ReleaseInfo? parsed = ParseReleaseElement(item, fallbackReleasesPageUrl, allowLoopbackHttp, includePreReleases);
                if (parsed is null)
                {
                    continue;
                }

                if (best is null || parsed.Version.IsNewerThan(best.Version))
                {
                    best = parsed;
                }
            }

            return best;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static ReleaseInfo? ParseReleaseElement(
        JsonElement root,
        string fallbackReleasesPageUrl,
        bool allowLoopbackHttp,
        bool includePreReleases)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        bool isPreRelease = GetBool(root, "prerelease");
        if (GetBool(root, "draft") || (isPreRelease && !includePreReleases))
        {
            return null;
        }

        string? tagName = GetString(root, "tag_name");
        if (!SemanticVersion.TryParse(tagName, out SemanticVersion? version) || version is null)
        {
            return null;
        }

        string? rawPageUrl = GetString(root, "html_url");
        string releasePageUrl = IsAllowedUrl(rawPageUrl, allowLoopbackHttp)
            ? rawPageUrl!
            : fallbackReleasesPageUrl;
        string releaseTitle = GetString(root, "name") ?? tagName!;

        string expectedMsiName = $"ISLA-{version.Normalized}.msi";
        string msiName = string.Empty;
        string msiUrl = string.Empty;
        string checksumsUrl = string.Empty;

        if (root.TryGetProperty("assets", out JsonElement assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement asset in assets.EnumerateArray())
            {
                if (asset.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                string? name = GetString(asset, "name");
                string? downloadUrl = GetString(asset, "browser_download_url");
                if (string.IsNullOrWhiteSpace(name) || !IsAllowedUrl(downloadUrl, allowLoopbackHttp))
                {
                    continue;
                }

                if (string.Equals(name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                {
                    checksumsUrl = downloadUrl!;
                }
                else if (string.Equals(name, expectedMsiName, StringComparison.OrdinalIgnoreCase) ||
                         (string.IsNullOrEmpty(msiUrl) && name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)))
                {
                    msiName = name;
                    msiUrl = downloadUrl!;
                }
            }
        }

        return new ReleaseInfo(
            version,
            tagName!,
            releasePageUrl,
            msiName,
            msiUrl,
            checksumsUrl,
            releaseTitle,
            isPreRelease);
    }

    private static Uri DeriveAllReleasesUri(Uri latestReleaseUri)
    {
        string text = latestReleaseUri.AbsoluteUri;
        if (text.EndsWith("/latest", StringComparison.OrdinalIgnoreCase))
        {
            return new Uri($"{text[..^7]}?per_page=15", UriKind.Absolute);
        }

        return latestReleaseUri;
    }

    public static string? ParseExpectedSha256(string checksumsContent, string targetFileName)
    {
        if (string.IsNullOrWhiteSpace(checksumsContent) || string.IsNullOrWhiteSpace(targetFileName))
        {
            return null;
        }

        string normalizedTarget = targetFileName.Trim();
        using StringReader reader = new(checksumsContent);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            Match match = ChecksumLinePattern.Match(trimmed);
            if (!match.Success)
            {
                continue;
            }

            string hash = match.Groups[1].Value.ToLowerInvariant();
            string assetName = match.Groups[2].Value.Trim();
            if (string.Equals(assetName, normalizedTarget, StringComparison.OrdinalIgnoreCase))
            {
                return hash;
            }
        }

        return null;
    }

    public static bool IsAllowedUrl(string? rawUrl, bool allowLoopbackHttp = false)
    {
        if (string.IsNullOrWhiteSpace(rawUrl) || !Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        string scheme = uri.Scheme;
        string host = uri.Host;
        if (string.IsNullOrEmpty(host))
        {
            return false;
        }

        if (allowLoopbackHttp &&
            string.Equals(scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            (string.Equals(host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (!string.Equals(scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return string.Equals(host, "github.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }

    private async Task<string> FetchTextAsync(Uri uri, int maxBytes, CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(RequestTimeout);

        using HttpRequestMessage request = new(HttpMethod.Get, uri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/plain"));
        request.Headers.UserAgent.ParseAdd(_userAgent);

        using HttpResponseMessage response = await _httpClient
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"Failed to fetch checksums (HTTP {(int)response.StatusCode}).");
        }

        ValidateRedirectedUri(response.RequestMessage?.RequestUri, _allowLoopbackHttp);

        await using Stream stream = await response.Content.ReadAsStreamAsync(timeoutCts.Token).ConfigureAwait(false);
        using MemoryStream buffer = new();
        byte[] chunk = new byte[4096];
        int read;
        while ((read = await stream.ReadAsync(chunk, timeoutCts.Token).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > maxBytes)
            {
                throw new InvalidDataException("Checksums file exceeded maximum allowed size.");
            }

            buffer.Write(chunk, 0, read);
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static HttpClient CreateDefaultHttpClient()
    {
        HttpClientHandler handler = new()
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.All,
        };
        return new HttpClient(handler, disposeHandler: true)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }

    private static Uri ValidateDownloadUri(string rawUrl, bool allowLoopbackHttp)
    {
        if (!IsAllowedUrl(rawUrl, allowLoopbackHttp))
        {
            throw new InvalidOperationException($"Untrusted update download URL rejected: {rawUrl}");
        }

        return new Uri(rawUrl.Trim(), UriKind.Absolute);
    }

    private static void ValidateRedirectedUri(Uri? finalUri, bool allowLoopbackHttp)
    {
        if (finalUri is null)
        {
            return;
        }

        if (allowLoopbackHttp &&
            string.Equals(finalUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            (string.Equals(finalUri.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(finalUri.Host, "localhost", StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        if (!string.Equals(finalUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Refused non-HTTPS redirect during update download: {finalUri}");
        }
    }

    private static string SanitizeMsiFileName(string assetName)
    {
        string clean = Path.GetFileName(assetName);
        if (!string.Equals(clean, assetName, StringComparison.Ordinal) ||
            clean.Contains("..", StringComparison.Ordinal) ||
            !clean.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"Invalid MSI asset filename: {assetName}");
        }

        return clean;
    }

    private static bool GetBool(JsonElement obj, string propertyName) =>
        obj.TryGetProperty(propertyName, out JsonElement prop) && prop.ValueKind == JsonValueKind.True;

    private static string? GetString(JsonElement obj, string propertyName) =>
        obj.TryGetProperty(propertyName, out JsonElement prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [GeneratedRegex(@"^([0-9a-fA-F]{64})\s+\*?(.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex ChecksumRegex();
}
