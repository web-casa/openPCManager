using System.Net.Http.Headers;
using OpenPCManager.Core.Scan;

namespace OpenPCManager.Windows;

/// <summary>
/// Hardened HTTPS fetcher for signed rule pack updates: HTTPS-only, no redirects, no cookies,
/// 15s timeout, and strict streaming byte cap matching <see cref="RulePackPolicy.MaxEnvelopeBytes"/>.
/// </summary>
public sealed class RulePackHttpFetcher : IRulePackFetcher, IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsClient;

    public RulePackHttpFetcher(HttpClient? httpClient = null)
    {
        if (httpClient is not null)
        {
            _http = httpClient;
            _ownsClient = false;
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
                Timeout = TimeSpan.FromSeconds(15),
            };
            var appVersion = typeof(RulePackHttpFetcher).Assembly.GetName().Version?.ToString(3) ?? "0.4.0";
            _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("openPCManager", appVersion));
            _ownsClient = true;
        }
    }

    public async Task<RulePackFetchResult> FetchAsync(Uri feedUri, CancellationToken cancel = default)
    {
        if (!RulePackPolicy.IsSafeFeedUri(feedUri))
        {
            return new(false, null, RulePackStatus.NetworkFailed, "Feed URL is not a safe HTTPS endpoint.");
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeoutCts.Token;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, feedUri);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new(false, null, RulePackStatus.NetworkFailed, $"HTTP {(int)response.StatusCode}");
            }

            if (response.Content.Headers.ContentLength is { } length && length > RulePackPolicy.MaxEnvelopeBytes)
            {
                return new(false, null, RulePackStatus.TooLarge, "Remote rule pack exceeds size limit.");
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

                if (buffer.Length + read > RulePackPolicy.MaxEnvelopeBytes)
                {
                    return new(false, null, RulePackStatus.TooLarge, "Remote rule pack exceeds size limit.");
                }

                buffer.Write(chunk, 0, read);
            }

            return new(true, buffer.ToArray());
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new(false, null, RulePackStatus.NetworkFailed, "Timeout");
        }
        catch (Exception e) when (e is HttpRequestException or IOException)
        {
            return new(false, null, RulePackStatus.NetworkFailed, e.GetType().Name);
        }
    }

    public void Dispose()
    {
        if (_ownsClient)
        {
            _http.Dispose();
        }
    }
}

/// <summary>
/// Manages local storage, offline import, opt-in manual online checks, and automatic fail-closed
/// fallback to built-in rules for signed rule packs.
/// </summary>
public sealed class RulePackStore
{
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "openPCManager",
        "rules",
        "active-pack.opcm-rules.json");

    private readonly string _filePath;
    private readonly IReadOnlyDictionary<string, string> _trustedKeysPem;
    private readonly TimeProvider _clock;
    private readonly IRulePackFetcher? _fetcher;

    public RulePackStore(
        string? filePath = null,
        IReadOnlyDictionary<string, string>? trustedKeysPem = null,
        TimeProvider? clock = null,
        IRulePackFetcher? fetcher = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath) ? DefaultPath : filePath;
        _trustedKeysPem = trustedKeysPem ?? RulePackPolicy.DefaultTrustedKeys;
        _clock = clock ?? TimeProvider.System;
        _fetcher = fetcher;
    }

    public string FilePath => _filePath;

    public ActiveRuleSet LoadActive()
    {
        if (!File.Exists(_filePath))
        {
            return BuiltIn(RulePackStatus.BuiltIn);
        }

        if (FileCleaner.HasReparsePointOnPath(_filePath))
        {
            return BuiltIn(RulePackStatus.IoError);
        }

        if (!TryReadBounded(_filePath, out var bytes, out var readStatus))
        {
            return BuiltIn(readStatus);
        }

        var verified = RulePackVerifier.VerifyAndBuild(
            bytes,
            _trustedKeysPem,
            Winapp2Rules.TryReadStrict,
            RuleCatalog.CoreProtectedRuleIds,
            _clock);

        if (verified.Status != RulePackStatus.Ok || verified.Pack is null)
        {
            return BuiltIn(verified.Status);
        }

        return new ActiveRuleSet(
            RuleCatalog.MergeWithPack(verified.Pack),
            verified.Pack.Metadata.RulesVersion,
            verified.Pack.Metadata,
            RulePackStatus.Ok);
    }

    public (RulePackStatus Status, ActiveRuleSet Active) ImportFile(string sourcePath)
    {
        var current = LoadActive();
        if (string.IsNullOrWhiteSpace(sourcePath) || !Path.IsPathFullyQualified(sourcePath) || !File.Exists(sourcePath))
        {
            return (RulePackStatus.IoError, current);
        }

        if (FileCleaner.HasReparsePointOnPath(sourcePath))
        {
            return (RulePackStatus.IoError, current);
        }

        if (!TryReadBounded(sourcePath, out var bytes, out var readStatus))
        {
            return (readStatus, current);
        }

        return ApplyEnvelope(bytes, current, detectUpToDate: false);
    }

    public (RulePackStatus Status, ActiveRuleSet Active) ImportBytes(byte[] envelopeBytes)
    {
        var current = LoadActive();
        return ApplyEnvelope(envelopeBytes, current, detectUpToDate: false);
    }

    public async Task<(RulePackStatus Status, ActiveRuleSet Active)> CheckOnlineAsync(
        bool allowOnline,
        Uri? feedUri = null,
        CancellationToken cancel = default)
    {
        var current = LoadActive();
        if (!allowOnline)
        {
            return (RulePackStatus.NetworkDisabled, current);
        }

        var targetUri = feedUri ?? new Uri(RulePackPolicy.OfficialFeedUrl);
        if (!RulePackPolicy.IsSafeFeedUri(targetUri))
        {
            return (RulePackStatus.NetworkFailed, current);
        }

        RulePackFetchResult fetched;
        if (_fetcher is not null)
        {
            fetched = await _fetcher.FetchAsync(targetUri, cancel).ConfigureAwait(false);
        }
        else
        {
            using var defaultFetcher = new RulePackHttpFetcher();
            fetched = await defaultFetcher.FetchAsync(targetUri, cancel).ConfigureAwait(false);
        }

        if (!fetched.Ok || fetched.EnvelopeBytes is null)
        {
            return (fetched.FailureStatus == RulePackStatus.Ok ? RulePackStatus.NetworkFailed : fetched.FailureStatus, current);
        }

        return ApplyEnvelope(fetched.EnvelopeBytes, current, detectUpToDate: true);
    }

    public ActiveRuleSet ResetToBuiltIn()
    {
        try
        {
            if (File.Exists(_filePath) && !FileCleaner.HasReparsePointOnPath(_filePath))
            {
                File.Delete(_filePath);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return BuiltIn(RulePackStatus.IoError);
        }

        return BuiltIn(RulePackStatus.BuiltIn);
    }

    private (RulePackStatus Status, ActiveRuleSet Active) ApplyEnvelope(
        byte[] envelopeBytes,
        ActiveRuleSet current,
        bool detectUpToDate)
    {
        var verified = RulePackVerifier.VerifyAndBuild(
            envelopeBytes,
            _trustedKeysPem,
            Winapp2Rules.TryReadStrict,
            RuleCatalog.CoreProtectedRuleIds,
            _clock,
            minExclusiveRevision: RulePackPolicy.BuiltInRevision,
            minInclusiveRevision: current.ActivePack?.Revision);

        if (verified.Status != RulePackStatus.Ok || verified.Pack is null)
        {
            return (verified.Status, current);
        }

        if (current.ActivePack is { } existing && existing.Revision == verified.Pack.Metadata.Revision)
        {
            if (string.Equals(existing.PayloadSha256, verified.Pack.Metadata.PayloadSha256, StringComparison.Ordinal))
            {
                return (detectUpToDate ? RulePackStatus.UpToDate : RulePackStatus.Ok, current);
            }

            // Same revision with different payload content is rejected as a downgrade/conflict.
            return (RulePackStatus.Downgrade, current);
        }

        if (FileCleaner.HasReparsePointOnPath(_filePath))
        {
            return (RulePackStatus.IoError, current);
        }

        string? tempPath = null;
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(_filePath))!;
            Directory.CreateDirectory(dir);
            tempPath = Path.Combine(dir, $".active-pack-{Guid.NewGuid():N}.tmp");
            using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(envelopeBytes);
                fs.Flush(flushToDisk: true);
            }

            if (FileCleaner.HasReparsePointOnPath(tempPath))
            {
                return (RulePackStatus.IoError, current);
            }

            File.Move(tempPath, _filePath, overwrite: true);
            tempPath = null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (RulePackStatus.IoError, current);
        }
        finally
        {
            if (tempPath is not null)
            {
                try { File.Delete(tempPath); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }

        var active = new ActiveRuleSet(
            RuleCatalog.MergeWithPack(verified.Pack),
            verified.Pack.Metadata.RulesVersion,
            verified.Pack.Metadata,
            RulePackStatus.Ok);
        return (RulePackStatus.Ok, active);
    }

    private static bool TryReadBounded(string path, out byte[] bytes, out RulePackStatus errorStatus)
    {
        bytes = [];
        errorStatus = RulePackStatus.IoError;
        try
        {
            using var stream = File.OpenRead(path);
            if (!stream.CanSeek)
            {
                return false;
            }

            if (stream.Length > RulePackPolicy.MaxEnvelopeBytes)
            {
                errorStatus = RulePackStatus.TooLarge;
                return false;
            }

            using var memory = new MemoryStream((int)Math.Min(stream.Length, RulePackPolicy.MaxEnvelopeBytes));
            var chunk = new byte[16 * 1024];
            while (true)
            {
                var read = stream.Read(chunk, 0, chunk.Length);
                if (read == 0)
                {
                    break;
                }

                if (memory.Length + read > RulePackPolicy.MaxEnvelopeBytes)
                {
                    errorStatus = RulePackStatus.TooLarge;
                    return false;
                }

                memory.Write(chunk, 0, read);
            }

            bytes = memory.ToArray();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            errorStatus = RulePackStatus.IoError;
            return false;
        }
    }

    private static ActiveRuleSet BuiltIn(RulePackStatus status) =>
        new(RuleCatalog.All, ScanRules.Version, null, status);
}
