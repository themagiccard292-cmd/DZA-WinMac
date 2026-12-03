using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DZA.Updater;

public sealed class RateLimitedException(DateTimeOffset resetUtc) : Exception("GitHub rate limit reached.")
{
    public DateTimeOffset ResetUtc { get; } = resetUtc;
}

public sealed record SignedManifestBlob(byte[] ManifestBytes, byte[] SignatureBytes, string ReleaseTag);

/// <summary>
/// Downloads the signed update manifest from GitHub Releases. Security properties:
///  * HTTPS only, and every request and redirect hop must target an allow-listed GitHub host;
///  * no credentials are embedded in the app; an optional token may be supplied at runtime (never stored in the
///    binary) for private repositories during development only;
///  * conditional requests (ETag) so polling every 15 minutes costs no rate-limit budget when nothing changed;
///  * size limits on everything downloaded.
/// The returned bytes are UNTRUSTED until <c>ManifestVerifier.Verify</c> checks the signature.
/// </summary>
public sealed class GitHubManifestClient : IManifestSource
{
    private const long MaxDownloadBytes = 512 * 1024;
    private static readonly string[] AllowedHostSuffixes =
        ["api.github.com", "github.com", "githubusercontent.com"];

    private readonly HttpClient _http;
    private readonly string _owner;
    private readonly string _repo;
    private readonly Func<string?> _tokenProvider;
    private string? _etag;
    private SignedManifestBlob? _cached;
    private string? _cachedChannel;

    public GitHubManifestClient(string owner, string repo, Func<string?>? tokenProvider = null, HttpMessageHandler? handler = null)
    {
        _owner = owner;
        _repo = repo;
        _tokenProvider = tokenProvider ?? (() => null);
        _http = handler is null
            ? new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(15) })
            : new HttpClient(handler);
        _http.Timeout = TimeSpan.FromSeconds(30);
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("DZAWinMac-Updater", "1"));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    }

    public static bool IsAllowedUri(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(uri.UserInfo) &&
        AllowedHostSuffixes.Any(s => uri.Host.Equals(s, StringComparison.OrdinalIgnoreCase) ||
                                     uri.Host.EndsWith("." + s, StringComparison.OrdinalIgnoreCase));

    /// <summary>Returns the newest published release that carries a manifest+signature for the channel, or null.</summary>
    public async Task<SignedManifestBlob?> FetchLatestAsync(string channel, CancellationToken ct)
    {
        var url = new Uri($"https://api.github.com/repos/{Uri.EscapeDataString(_owner)}/{Uri.EscapeDataString(_repo)}/releases?per_page=30");
        using var request = NewRequest(url);
        if (_etag is not null && _cachedChannel == channel)
        {
            request.Headers.TryAddWithoutValidation("If-None-Match", _etag);
        }

        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        ThrowIfRateLimited(response);

        if (response.StatusCode == HttpStatusCode.NotModified && _cached is not null && _cachedChannel == channel)
        {
            return _cached;
        }
        response.EnsureSuccessStatusCode();

        var json = await ReadLimitedAsync(response, 4 * 1024 * 1024, ct).ConfigureAwait(false);
        var releases = JsonSerializer.Deserialize<List<GhRelease>>(json) ?? [];

        var manifestName = $"update-manifest.{channel.ToLowerInvariant()}.json";
        var sigName = manifestName + ".sig";

        foreach (var release in releases.Where(r => !r.Draft))
        {
            var manifestAsset = release.Assets.FirstOrDefault(a => a.Name == manifestName);
            var sigAsset = release.Assets.FirstOrDefault(a => a.Name == sigName);
            if (manifestAsset is null || sigAsset is null)
            {
                continue;   // incomplete release: ignored (Test: "Incomplete GitHub release is ignored")
            }

            var manifest = await DownloadAssetAsync(manifestAsset, ct).ConfigureAwait(false);
            var sig = await DownloadAssetAsync(sigAsset, ct).ConfigureAwait(false);
            _cached = new SignedManifestBlob(manifest, sig, release.TagName ?? string.Empty);
            _cachedChannel = channel;
            _etag = response.Headers.ETag?.ToString();
            return _cached;
        }

        _cached = null;
        _cachedChannel = channel;
        _etag = response.Headers.ETag?.ToString();
        return null;
    }

    private async Task<byte[]> DownloadAssetAsync(GhAsset asset, CancellationToken ct)
    {
        if (!Uri.TryCreate(asset.BrowserDownloadUrl, UriKind.Absolute, out var uri) || !IsAllowedUri(uri))
        {
            throw new InvalidOperationException("Release asset URL is not an allowed HTTPS GitHub address.");
        }

        for (var hop = 0; hop < 5; hop++)
        {
            using var request = NewRequest(uri);
            request.Headers.Accept.Clear();
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
            // Do not forward the token to a different host (e.g. the CDN after a redirect).
            if (!uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) &&
                !uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase))
            {
                request.Headers.Authorization = null;
            }

            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Moved or HttpStatusCode.Found or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                var location = response.Headers.Location
                    ?? throw new InvalidOperationException("Redirect without a Location header.");
                uri = location.IsAbsoluteUri ? location : new Uri(uri, location);
                if (!IsAllowedUri(uri))
                {
                    throw new InvalidOperationException("Redirect target is not an allowed HTTPS GitHub address.");
                }
                continue;
            }
            ThrowIfRateLimited(response);
            response.EnsureSuccessStatusCode();
            return await ReadLimitedAsync(response, MaxDownloadBytes, ct).ConfigureAwait(false);
        }
        throw new InvalidOperationException("Too many redirects.");
    }

    private HttpRequestMessage NewRequest(Uri uri)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        var token = _tokenProvider();
        if (!string.IsNullOrWhiteSpace(token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        return request;
    }

    private static void ThrowIfRateLimited(HttpResponseMessage response)
    {
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests &&
            response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) && remaining.FirstOrDefault() == "0" &&
            response.Headers.TryGetValues("X-RateLimit-Reset", out var reset) &&
            long.TryParse(reset.FirstOrDefault(), out var epoch))
        {
            throw new RateLimitedException(DateTimeOffset.FromUnixTimeSeconds(epoch));
        }
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            throw new RateLimitedException(DateTimeOffset.UtcNow.AddMinutes(10));
        }
    }

    private static async Task<byte[]> ReadLimitedAsync(HttpResponseMessage response, long max, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength is { } len && len > max)
        {
            throw new InvalidOperationException("Response is larger than the allowed limit.");
        }
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            if (ms.Length + read > max)
            {
                throw new InvalidOperationException("Response exceeded the allowed size.");
            }
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    public void Dispose() => _http.Dispose();

    private sealed class GhRelease
    {
        [JsonPropertyName("tag_name")] public string? TagName { get; set; }
        [JsonPropertyName("draft")] public bool Draft { get; set; }
        [JsonPropertyName("assets")] public List<GhAsset> Assets { get; set; } = [];
    }

    private sealed class GhAsset
    {
        [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
        [JsonPropertyName("browser_download_url")] public string BrowserDownloadUrl { get; set; } = string.Empty;
    }
}
