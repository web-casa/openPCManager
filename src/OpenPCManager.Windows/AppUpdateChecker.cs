using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenPCManager.Core.Updates;

namespace OpenPCManager.Windows;

/// <summary>
/// Strictly manual, opt-in GitHub Release update checker.
/// Never contacts the network unless <c>allowOnlineCheck</c> is explicitly <see langword="true"/>,
/// reads a bounded JSON payload from the fixed official endpoint, validates release URLs, and
/// NEVER downloads or executes binaries.
/// </summary>
public sealed partial class AppUpdateChecker : IAppUpdateChecker, IDisposable
{
    private static readonly Uri OfficialApiUri = new(AppUpdatePolicy.OfficialReleasesApiUrl, UriKind.Absolute);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);

    private readonly string _currentVersion;
    private readonly HttpClient _http;
    private readonly bool _ownsClient;

    public AppUpdateChecker(
        string? currentVersion = null,
        HttpMessageHandler? httpMessageHandler = null,
        bool disposeHandler = false)
    {
        _currentVersion = string.IsNullOrWhiteSpace(currentVersion)
            ? DetectAssemblyVersion()
            : currentVersion.Trim();

        if (httpMessageHandler is not null)
        {
            _http = new HttpClient(httpMessageHandler, disposeHandler)
            {
                Timeout = RequestTimeout,
            };
        }
        else
        {
            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
            };
            _http = new HttpClient(handler, disposeHandler: true)
            {
                Timeout = RequestTimeout,
            };
        }

        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("openPCManager", SanitizeUserAgentVersion(_currentVersion)));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        _http.DefaultRequestHeaders.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        _ownsClient = true;
    }

    public string CurrentVersion => _currentVersion;

    public async Task<AppUpdateCheckResult> CheckForUpdatesAsync(
        bool allowOnlineCheck = false,
        CancellationToken cancel = default)
    {
        if (!allowOnlineCheck)
        {
            return new AppUpdateCheckResult(
                AppUpdateCheckStatus.DisabledOffline,
                _currentVersion,
                LatestVersion: null,
                ReleasePageUrl: null,
                ReleaseNotesSummary: null,
                Assets: []);
        }

        if (cancel.IsCancellationRequested)
        {
            return FailedOrCancelled(AppUpdateCheckStatus.Cancelled, "Update check cancelled.");
        }

        if (!SemVerComparer.TryParse(_currentVersion, out var currentSemVer))
        {
            return FailedOrCancelled(AppUpdateCheckStatus.Failed, $"Invalid current version '{_currentVersion}'.");
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeoutCts.CancelAfter(RequestTimeout);
        var token = timeoutCts.Token;

        byte[] payloadBytes;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, OfficialApiUri);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return FailedOrCancelled(AppUpdateCheckStatus.Failed, $"HTTP {(int)response.StatusCode}");
            }

            if (response.Content.Headers.ContentLength is { } contentLength && contentLength > AppUpdatePolicy.MaxResponseBytes)
            {
                return FailedOrCancelled(AppUpdateCheckStatus.Failed, "Release metadata response exceeds size limit.");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            while (true)
            {
                var read = await stream.ReadAsync(chunk, token).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                if (buffer.Length + read > AppUpdatePolicy.MaxResponseBytes)
                {
                    return FailedOrCancelled(AppUpdateCheckStatus.Failed, "Release metadata response exceeds size limit.");
                }

                buffer.Write(chunk, 0, read);
            }

            payloadBytes = buffer.ToArray();
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return FailedOrCancelled(AppUpdateCheckStatus.Cancelled, "Update check cancelled.");
        }
        catch (OperationCanceledException)
        {
            return FailedOrCancelled(AppUpdateCheckStatus.Failed, "Request timed out.");
        }
        catch (Exception e) when (e is HttpRequestException or IOException)
        {
            return FailedOrCancelled(AppUpdateCheckStatus.Failed, e.GetType().Name);
        }

        return ParseReleasePayload(payloadBytes, currentSemVer);
    }

    private AppUpdateCheckResult ParseReleasePayload(ReadOnlySpan<byte> jsonBytes, SemVer currentSemVer)
    {
        if (jsonBytes.IsEmpty)
        {
            return FailedOrCancelled(AppUpdateCheckStatus.Failed, "Empty release metadata response.");
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(jsonBytes.ToArray(), new JsonDocumentOptions
            {
                MaxDepth = 16,
                AllowTrailingCommas = false,
            });
        }
        catch (JsonException)
        {
            return FailedOrCancelled(AppUpdateCheckStatus.Failed, "Malformed release metadata JSON.");
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return FailedOrCancelled(AppUpdateCheckStatus.Failed, "Release metadata root must be a JSON object.");
            }

            var tagName = GetOptionalString(root, "tag_name");
            if (!SemVerComparer.TryParse(tagName, out var latestSemVer))
            {
                return FailedOrCancelled(AppUpdateCheckStatus.Failed, "Release tag is missing or not a valid SemVer version.");
            }

            var rawHtmlUrl = GetOptionalString(root, "html_url");
            var safeReleasePageUrl = AppUpdatePolicy.IsSafeReleasePageUrl(rawHtmlUrl)
                ? rawHtmlUrl!.Trim()
                : null;

            var body = GetOptionalString(root, "body");
            var bodyChecksums = ParseBodySha256Sums(body);
            var summary = BuildReleaseNotesSummary(body);

            var assets = ParseAssets(root, bodyChecksums);
            var status = SemVerComparer.Compare(latestSemVer, currentSemVer) > 0
                ? AppUpdateCheckStatus.UpdateAvailable
                : AppUpdateCheckStatus.UpToDate;

            return new AppUpdateCheckResult(
                status,
                _currentVersion,
                latestSemVer.ToString(),
                safeReleasePageUrl,
                summary,
                assets);
        }
    }

    private static List<AppReleaseAsset> ParseAssets(JsonElement root, IReadOnlyDictionary<string, string> bodyChecksums)
    {
        var result = new List<AppReleaseAsset>();
        if (!root.TryGetProperty("assets", out var assetsProp) || assetsProp.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var item in assetsProp.EnumerateArray())
        {
            if (result.Count >= AppUpdatePolicy.MaxAssets)
            {
                break;
            }

            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var name = GetOptionalString(item, "name");
            if (!IsSafeAssetName(name))
            {
                continue;
            }

            long sizeBytes = 0;
            if (item.TryGetProperty("size", out var sizeProp)
                && sizeProp.ValueKind == JsonValueKind.Number
                && sizeProp.TryGetInt64(out var parsedSize)
                && parsedSize >= 0)
            {
                sizeBytes = parsedSize;
            }

            var digest = NormalizeSha256Digest(GetOptionalString(item, "digest"));
            if (digest is null && bodyChecksums.TryGetValue(name!, out var fallbackDigest))
            {
                digest = fallbackDigest;
            }

            result.Add(new AppReleaseAsset(name!, sizeBytes, digest));
        }

        return result;
    }

    internal static Dictionary<string, string> ParseBodySha256Sums(string? body)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(body))
        {
            return map;
        }

        foreach (var rawLine in body.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim().Trim('`');
            var match = Sha256SumLineRegex().Match(line);
            if (!match.Success)
            {
                continue;
            }

            var hash = match.Groups["hash"].Value.ToLowerInvariant();
            var fileName = match.Groups["file"].Value.Trim();
            // If a line contains a relative path like "./asset.zip", compare only the safe basename.
            if (fileName.Contains('/') || fileName.Contains('\\'))
            {
                fileName = Path.GetFileName(fileName.Replace('\\', '/'));
            }

            if (IsSafeAssetName(fileName))
            {
                map.TryAdd(fileName, hash);
            }
        }

        return map;
    }

    internal static string? NormalizeSha256Digest(string? rawDigest)
    {
        if (string.IsNullOrWhiteSpace(rawDigest))
        {
            return null;
        }

        var trimmed = rawDigest.Trim();
        if (trimmed.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed["sha256:".Length..].Trim();
        }

        return HexSha256Regex().IsMatch(trimmed) ? trimmed.ToLowerInvariant() : null;
    }

    private static string? BuildReleaseNotesSummary(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        var normalized = body.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var sb = new StringBuilder(Math.Min(normalized.Length, AppUpdatePolicy.MaxReleaseNotesSummaryLength + 1));
        foreach (var ch in normalized)
        {
            if (ch is '\n' or '\t' || !char.IsControl(ch))
            {
                sb.Append(ch);
                if (sb.Length > AppUpdatePolicy.MaxReleaseNotesSummaryLength)
                {
                    break;
                }
            }
        }

        var cleaned = sb.ToString().Trim();
        if (cleaned.Length == 0)
        {
            return null;
        }

        if (cleaned.Length > AppUpdatePolicy.MaxReleaseNotesSummaryLength)
        {
            return cleaned[..(AppUpdatePolicy.MaxReleaseNotesSummaryLength - 1)].TrimEnd() + "…";
        }

        return cleaned;
    }

    private static bool IsSafeAssetName(string? name) =>
        !string.IsNullOrWhiteSpace(name)
        && name.Length <= 255
        && name is not ("." or "..")
        && name.IndexOfAny(['/', '\\']) < 0
        && !name.Any(char.IsControl);

    private static string? GetOptionalString(JsonElement obj, string propertyName) =>
        obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private AppUpdateCheckResult FailedOrCancelled(AppUpdateCheckStatus status, string error) =>
        new(status, _currentVersion, LatestVersion: null, ReleasePageUrl: null, ReleaseNotesSummary: null, Assets: [], Error: error);

    private static string DetectAssemblyVersion()
    {
        var ver = typeof(AppUpdateChecker).Assembly.GetName().Version;
        return ver is null ? "0.0.0" : $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}";
    }

    private static string SanitizeUserAgentVersion(string version)
    {
        var trimmed = version.Trim().TrimStart('v', 'V');
        return SafeUserAgentVersionRegex().IsMatch(trimmed) ? trimmed : "0.0.0";
    }

    [GeneratedRegex(@"^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex HexSha256Regex();

    [GeneratedRegex(@"^(?:sha256:)?(?<hash>[0-9a-fA-F]{64})\s+\*?(?<file>[^\s`]+)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Sha256SumLineRegex();

    [GeneratedRegex(@"^[0-9A-Za-z._+-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeUserAgentVersionRegex();

    public void Dispose()
    {
        if (_ownsClient)
        {
            _http.Dispose();
        }
    }
}
