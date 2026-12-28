using System.Net;
using System.Text.Json;
using OpenPCManager.Core.Security;

namespace OpenPCManager.Windows;

/// <summary>
/// Strictly opt-in SHA-256 hash-only reputation lookup client.
/// Defaults to offline refusal (<c>allowOnlineLookup = false</c>) and NEVER uploads raw file contents or paths.
/// </summary>
public sealed class HashReputationClient : IHashReputationClient, IDisposable
{
    public const int Sha256HexLength = 64;
    public const int MaxResponseBytes = 1024 * 1024;
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly Uri? _endpointBaseUri;
    private readonly string? _apiKey;
    private readonly string _providerName;

    public HashReputationClient(
        Uri? endpointBaseUri = null,
        string? apiKey = null,
        string providerName = "HashOnlyLookup",
        HttpMessageHandler? httpHandler = null,
        TimeSpan? timeout = null)
    {
        if (endpointBaseUri is not null && !endpointBaseUri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Hash reputation endpoint must use HTTPS.", nameof(endpointBaseUri));
        }

        _endpointBaseUri = endpointBaseUri;
        _apiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim();
        _providerName = string.IsNullOrWhiteSpace(providerName) ? "HashOnlyLookup" : providerName.Trim();
        _httpClient = httpHandler is not null
            ? new HttpClient(httpHandler, disposeHandler: false)
            : new HttpClient(new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
            }, disposeHandler: true);
        _httpClient.Timeout = timeout ?? DefaultTimeout;
        _ownsHttpClient = true;
    }

    public bool IsConfigured => _endpointBaseUri is not null;

    public static bool IsValidSha256Hex(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length != Sha256HexLength)
        {
            return false;
        }

        foreach (var ch in value)
        {
            var isHex = (ch >= '0' && ch <= '9')
                || (ch >= 'a' && ch <= 'f')
                || (ch >= 'A' && ch <= 'F');
            if (!isHex)
            {
                return false;
            }
        }

        return true;
    }

    public async Task<HashReputationResult> LookupSha256Async(
        string sha256Hex,
        bool allowOnlineLookup = false,
        CancellationToken cancel = default)
    {
        var raw = sha256Hex ?? "";
        if (!allowOnlineLookup)
        {
            return new HashReputationResult(
                Status: HashReputationStatus.OfflineRefused,
                Sha256: raw,
                Provider: _providerName,
                Detail: "Online hash lookup is disabled by default (opt-in required).");
        }

        if (!IsValidSha256Hex(raw))
        {
            return new HashReputationResult(
                Status: HashReputationStatus.InvalidHash,
                Sha256: raw,
                Provider: _providerName,
                Detail: "Input must be a 64-character hexadecimal SHA-256 digest.");
        }

        if (_endpointBaseUri is null)
        {
            return new HashReputationResult(
                Status: HashReputationStatus.OfflineRefused,
                Sha256: raw.ToLowerInvariant(),
                Provider: _providerName,
                Detail: "No HTTPS hash-lookup endpoint is configured.");
        }

        if (cancel.IsCancellationRequested)
        {
            return new HashReputationResult(
                Status: HashReputationStatus.Cancelled,
                Sha256: raw.ToLowerInvariant(),
                Provider: _providerName,
                Detail: "Lookup cancelled.");
        }

        var normalizedHash = raw.ToLowerInvariant();
        var baseText = _endpointBaseUri.AbsoluteUri.TrimEnd('/');
        var requestUri = new Uri($"{baseText}/{normalizedHash}", UriKind.Absolute);

        using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
        request.Headers.Accept.ParseAdd("application/json");
        if (_apiKey is not null)
        {
            request.Headers.TryAddWithoutValidation("x-apikey", _apiKey);
        }

        try
        {
            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
            var checkedAt = DateTimeOffset.UtcNow;

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new HashReputationResult(
                    Status: HashReputationStatus.NotFound,
                    Sha256: normalizedHash,
                    Provider: _providerName,
                    Detail: "Hash not found in reputation database.",
                    CheckedAtUtc: checkedAt);
            }

            if ((int)response.StatusCode is >= 300 and < 400)
            {
                return new HashReputationResult(
                    Status: HashReputationStatus.Error,
                    Sha256: normalizedHash,
                    Provider: _providerName,
                    Detail: $"Redirect rejected (HTTP {(int)response.StatusCode}); API credentials are never forwarded across redirects.",
                    CheckedAtUtc: checkedAt);
            }

            if (!response.IsSuccessStatusCode)
            {
                return new HashReputationResult(
                    Status: HashReputationStatus.Error,
                    Sha256: normalizedHash,
                    Provider: _providerName,
                    Detail: $"Reputation endpoint returned HTTP {(int)response.StatusCode}.",
                    CheckedAtUtc: checkedAt);
            }

            if (response.Content.Headers.ContentLength is > MaxResponseBytes)
            {
                return new HashReputationResult(
                    Status: HashReputationStatus.Error,
                    Sha256: normalizedHash,
                    Provider: _providerName,
                    Detail: $"Reputation response exceeded {MaxResponseBytes} bytes.",
                    CheckedAtUtc: checkedAt);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
            using var ms = new MemoryStream();
            var buffer = new byte[16 * 1024];
            long totalRead = 0;
            while (true)
            {
                var read = await stream.ReadAsync(buffer, cancel).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                totalRead += read;
                if (totalRead > MaxResponseBytes)
                {
                    return new HashReputationResult(
                        Status: HashReputationStatus.Error,
                        Sha256: normalizedHash,
                        Provider: _providerName,
                        Detail: $"Reputation response exceeded {MaxResponseBytes} bytes.",
                        CheckedAtUtc: checkedAt);
                }

                ms.Write(buffer, 0, read);
            }

            var body = System.Text.Encoding.UTF8.GetString(ms.ToArray());
            var (positives, total) = ParseCounts(body);

            return new HashReputationResult(
                Status: HashReputationStatus.Found,
                Sha256: normalizedHash,
                Provider: _providerName,
                Positives: positives,
                TotalEngines: total,
                Detail: positives is not null && total is not null
                    ? $"{positives}/{total} engines flagged this hash."
                    : "Reputation record retrieved.",
                CheckedAtUtc: checkedAt);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return new HashReputationResult(
                Status: HashReputationStatus.Cancelled,
                Sha256: normalizedHash,
                Provider: _providerName,
                Detail: "Lookup cancelled.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            return new HashReputationResult(
                Status: HashReputationStatus.Error,
                Sha256: normalizedHash,
                Provider: _providerName,
                Detail: ex.Message,
                CheckedAtUtc: DateTimeOffset.UtcNow);
        }
    }

    private static (int? Positives, int? Total) ParseCounts(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return (null, null);
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, null);
            }

            // Generic schema: { "positives": n, "total": m }
            if (root.TryGetProperty("positives", out var posProp)
                && posProp.ValueKind == JsonValueKind.Number
                && posProp.TryGetInt32(out var posVal))
            {
                int? totVal = null;
                if (root.TryGetProperty("total", out var totProp)
                    && totProp.ValueKind == JsonValueKind.Number
                    && totProp.TryGetInt32(out var parsedTot))
                {
                    totVal = parsedTot;
                }

                return (posVal, totVal);
            }

            // VirusTotal v3 schema: { "data": { "attributes": { "last_analysis_stats": { ... } } } }
            if (root.TryGetProperty("data", out var data)
                && data.ValueKind == JsonValueKind.Object
                && data.TryGetProperty("attributes", out var attrs)
                && attrs.ValueKind == JsonValueKind.Object
                && attrs.TryGetProperty("last_analysis_stats", out var stats)
                && stats.ValueKind == JsonValueKind.Object)
            {
                var malicious = ReadInt(stats, "malicious");
                var suspicious = ReadInt(stats, "suspicious");
                var undetected = ReadInt(stats, "undetected");
                var harmless = ReadInt(stats, "harmless");
                var positives = malicious + suspicious;
                var total = positives + undetected + harmless;
                if (total > 0 || positives > 0)
                {
                    return (positives, total);
                }
            }
        }
        catch (JsonException)
        {
        }

        return (null, null);
    }

    private static int ReadInt(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var val)
            ? Math.Max(0, val)
            : 0;

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}
