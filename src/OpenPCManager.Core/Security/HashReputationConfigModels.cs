using System.Net;

namespace OpenPCManager.Core.Security;

/// <summary>Public (non-secret) configuration snapshot for the BYOK hash-only reputation client.</summary>
public sealed record HashReputationConfig(
    bool Enabled,
    string? EndpointBaseUrl,
    string? ProviderName,
    bool HasApiKey)
{
    public static HashReputationConfig Disabled { get; } = new(false, null, null, false);
}

/// <summary>Decrypted credentials for the BYOK hash-only reputation client. Never log or serialize in plaintext.</summary>
public sealed record HashReputationCredentials(
    bool Enabled,
    Uri? EndpointBaseUri,
    string? ProviderName,
    string? ApiKey)
{
    public static HashReputationCredentials Disabled { get; } = new(false, null, null, null);
}

/// <summary>Encrypted local store for optional user-supplied hash-only reputation endpoint settings.</summary>
public interface IHashReputationConfigStore
{
    HashReputationConfig Load();

    HashReputationCredentials LoadCredentials();

    void Save(bool enabled, string? endpointBaseUrl, string? providerName, string? apiKey);

    void Clear();
}

/// <summary>Strict validation rules for BYOK hash-reputation endpoint URLs and metadata.</summary>
public static class HashReputationConfigPolicy
{
    public const int MaxEndpointUrlLength = 512;
    public const int MaxProviderNameLength = 64;
    public const int MaxApiKeyLength = 512;

    public static bool TryValidateEndpointBaseUrl(string? rawUrl, out Uri? uri, out string? error)
    {
        uri = null;
        error = null;

        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            error = "Endpoint URL is required.";
            return false;
        }

        if (ContainsControlChars(rawUrl))
        {
            error = "Endpoint URL must not contain control characters.";
            return false;
        }

        var trimmed = rawUrl.Trim();
        if (trimmed.Length > MaxEndpointUrlLength)
        {
            error = $"Endpoint URL must not exceed {MaxEndpointUrlLength} characters.";
            return false;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed) || parsed is null)
        {
            error = "Endpoint URL must be a valid absolute HTTPS URL.";
            return false;
        }

        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            error = "Endpoint URL must use HTTPS.";
            return false;
        }

        if (!string.IsNullOrEmpty(parsed.UserInfo))
        {
            error = "Endpoint URL must not contain embedded credentials (userinfo).";
            return false;
        }

        if (!string.IsNullOrEmpty(parsed.Query) || !string.IsNullOrEmpty(parsed.Fragment))
        {
            error = "Endpoint URL must not contain query parameters or fragments.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(parsed.Host) || IsLoopbackOrUnspecifiedHost(parsed))
        {
            error = "Endpoint URL must not target localhost, loopback, or unspecified addresses.";
            return false;
        }

        uri = parsed;
        return true;
    }

    public static bool ContainsControlChars(string value)
    {
        foreach (var ch in value)
        {
            if (ch < 0x20 || ch == 0x7F)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsLoopbackOrUnspecifiedHost(Uri uri)
    {
        if (uri.IsLoopback)
        {
            return true;
        }

        var host = uri.DnsSafeHost;
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (IPAddress.TryParse(host, out var ip))
        {
            if (IPAddress.IsLoopback(ip)
                || ip.Equals(IPAddress.Any)
                || ip.Equals(IPAddress.IPv6Any))
            {
                return true;
            }

            if (ip.IsIPv4MappedToIPv6)
            {
                var mapped = ip.MapToIPv4();
                return IPAddress.IsLoopback(mapped) || mapped.Equals(IPAddress.Any);
            }
        }

        return false;
    }
}
