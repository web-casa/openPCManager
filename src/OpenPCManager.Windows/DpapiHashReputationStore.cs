using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenPCManager.Core.Security;

namespace OpenPCManager.Windows;

/// <summary>
/// Windows DPAPI-backed local store for optional BYOK hash-only reputation settings.
/// Encrypts the JSON payload under <c>CurrentUser</c> scope with application entropy
/// via <c>crypt32.dll</c> (<c>CryptProtectData</c> / <c>CryptUnprotectData</c>) without
/// extra package dependencies. Never logs or prints API keys.
/// </summary>
public sealed class DpapiHashReputationStore : IHashReputationConfigStore
{
    public const int MaxFileBytes = 64 * 1024;
    private const int CurrentSchemaVersion = 1;
    private const int CryptProtectUiForbidden = 0x1;

    private static readonly byte[] EntropyBytes = Encoding.UTF8.GetBytes("openPCManager-hash-reputation-v1");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = false,
        MaxDepth = 8,
    };

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "openPCManager",
        "hash-reputation.dat");

    private readonly string _filePath;

    public DpapiHashReputationStore(string? filePath = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath) ? DefaultPath : Path.GetFullPath(filePath);
    }

    public string FilePath => _filePath;

    public HashReputationConfig Load()
    {
        var creds = LoadCredentials();
        return new HashReputationConfig(
            Enabled: creds.Enabled,
            EndpointBaseUrl: creds.EndpointBaseUri?.AbsoluteUri,
            ProviderName: creds.ProviderName,
            HasApiKey: !string.IsNullOrEmpty(creds.ApiKey));
    }

    public HashReputationCredentials LoadCredentials()
    {
        if (!File.Exists(_filePath) || FileCleaner.HasReparsePointOnPath(_filePath))
        {
            return HashReputationCredentials.Disabled;
        }

        byte[] encrypted;
        try
        {
            using var stream = new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length is <= 0 or > MaxFileBytes)
            {
                return HashReputationCredentials.Disabled;
            }

            encrypted = new byte[stream.Length];
            stream.ReadExactly(encrypted);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return HashReputationCredentials.Disabled;
        }

        byte[]? plaintext = null;
        try
        {
            if (!TryUnprotectCurrentUser(encrypted, EntropyBytes, out plaintext) || plaintext is null || plaintext.Length == 0)
            {
                return HashReputationCredentials.Disabled;
            }

            var payload = JsonSerializer.Deserialize<StoredPayload>(plaintext, JsonOptions);
            if (payload is null || payload.SchemaVersion != CurrentSchemaVersion)
            {
                return HashReputationCredentials.Disabled;
            }

            var providerName = NormalizeOptionalText(payload.ProviderName, HashReputationConfigPolicy.MaxProviderNameLength);
            var apiKey = NormalizeOptionalText(payload.ApiKey, HashReputationConfigPolicy.MaxApiKeyLength);
            if (providerName is null && !string.IsNullOrWhiteSpace(payload.ProviderName))
            {
                return HashReputationCredentials.Disabled;
            }

            if (apiKey is null && !string.IsNullOrWhiteSpace(payload.ApiKey))
            {
                return HashReputationCredentials.Disabled;
            }

            Uri? endpointUri = null;
            if (!string.IsNullOrWhiteSpace(payload.EndpointBaseUrl))
            {
                if (!HashReputationConfigPolicy.TryValidateEndpointBaseUrl(payload.EndpointBaseUrl, out endpointUri, out _))
                {
                    return HashReputationCredentials.Disabled;
                }
            }

            if (payload.Enabled && endpointUri is null)
            {
                return HashReputationCredentials.Disabled;
            }

            return new HashReputationCredentials(
                Enabled: payload.Enabled,
                EndpointBaseUri: endpointUri,
                ProviderName: providerName,
                ApiKey: apiKey);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or CryptographicException)
        {
            return HashReputationCredentials.Disabled;
        }
        finally
        {
            if (plaintext is not null)
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }
        }
    }

    public void Save(bool enabled, string? endpointBaseUrl, string? providerName, string? apiKey)
    {
        Uri? validatedUri = null;
        if (enabled || !string.IsNullOrWhiteSpace(endpointBaseUrl))
        {
            if (!HashReputationConfigPolicy.TryValidateEndpointBaseUrl(endpointBaseUrl, out validatedUri, out var urlError))
            {
                throw new ArgumentException(urlError ?? "Invalid hash reputation endpoint URL.", nameof(endpointBaseUrl));
            }
        }

        string? normalizedProvider = null;
        if (!string.IsNullOrWhiteSpace(providerName))
        {
            if (HashReputationConfigPolicy.ContainsControlChars(providerName))
            {
                throw new ArgumentException("Provider name must not contain control characters.", nameof(providerName));
            }

            normalizedProvider = providerName.Trim();
            if (normalizedProvider.Length > HashReputationConfigPolicy.MaxProviderNameLength)
            {
                throw new ArgumentException(
                    $"Provider name must not exceed {HashReputationConfigPolicy.MaxProviderNameLength} characters.",
                    nameof(providerName));
            }
        }

        string? normalizedKey = null;
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            if (HashReputationConfigPolicy.ContainsControlChars(apiKey))
            {
                throw new ArgumentException("API key must not contain control characters.", nameof(apiKey));
            }

            normalizedKey = apiKey.Trim();
            if (normalizedKey.Length > HashReputationConfigPolicy.MaxApiKeyLength)
            {
                throw new ArgumentException(
                    $"API key must not exceed {HashReputationConfigPolicy.MaxApiKeyLength} characters.",
                    nameof(apiKey));
            }
        }

        if (FileCleaner.HasReparsePointOnPath(_filePath))
        {
            throw new IOException("Refusing to write configuration through a reparse point.");
        }

        var payload = new StoredPayload(
            SchemaVersion: CurrentSchemaVersion,
            Enabled: enabled,
            EndpointBaseUrl: validatedUri?.AbsoluteUri,
            ProviderName: normalizedProvider,
            ApiKey: normalizedKey);

        byte[]? plaintext = null;
        byte[] encrypted;
        try
        {
            plaintext = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
            encrypted = ProtectCurrentUser(plaintext, EntropyBytes);
        }
        finally
        {
            if (plaintext is not null)
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }
        }

        if (encrypted.Length > MaxFileBytes)
        {
            throw new InvalidOperationException("Encrypted configuration exceeds maximum allowed size.");
        }

        var dir = Path.GetDirectoryName(_filePath)
            ?? throw new InvalidOperationException("Configuration path has no parent directory.");
        Directory.CreateDirectory(dir);

        var tempPath = Path.Combine(dir, $".hash-reputation-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(encrypted);
                fs.Flush(flushToDisk: true);
            }

            if (FileCleaner.HasReparsePointOnPath(tempPath))
            {
                throw new IOException("Refusing to move configuration from a reparse point.");
            }

            File.Move(tempPath, _filePath, overwrite: true);
            tempPath = string.Empty;
        }
        finally
        {
            if (!string.IsNullOrEmpty(tempPath))
            {
                try { File.Delete(tempPath); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    public void Clear()
    {
        if (!File.Exists(_filePath))
        {
            return;
        }

        if (FileCleaner.HasReparsePointOnPath(_filePath))
        {
            throw new IOException("Refusing to delete configuration through a reparse point.");
        }

        File.Delete(_filePath);
    }

    private static string? NormalizeOptionalText(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (HashReputationConfigPolicy.ContainsControlChars(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : null;
    }

    private static byte[] ProtectCurrentUser(byte[] plaintext, byte[] entropy)
    {
        var dataHandle = GCHandle.Alloc(plaintext, GCHandleType.Pinned);
        var entropyHandle = GCHandle.Alloc(entropy, GCHandleType.Pinned);
        var outBlob = default(DataBlob);
        try
        {
            var inBlob = new DataBlob
            {
                cbData = plaintext.Length,
                pbData = dataHandle.AddrOfPinnedObject(),
            };
            var entropyBlob = new DataBlob
            {
                cbData = entropy.Length,
                pbData = entropyHandle.AddrOfPinnedObject(),
            };

            if (!CryptProtectData(
                ref inBlob,
                szDataDescr: null,
                ref entropyBlob,
                pvReserved: IntPtr.Zero,
                pPromptStruct: IntPtr.Zero,
                dwFlags: CryptProtectUiForbidden,
                out outBlob))
            {
                throw new CryptographicException($"DPAPI encryption failed (Win32 error {Marshal.GetLastWin32Error()}).");
            }

            var protectedBytes = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, protectedBytes, 0, outBlob.cbData);
            return protectedBytes;
        }
        finally
        {
            if (outBlob.pbData != IntPtr.Zero)
            {
                _ = LocalFree(outBlob.pbData);
            }

            if (entropyHandle.IsAllocated)
            {
                entropyHandle.Free();
            }

            if (dataHandle.IsAllocated)
            {
                dataHandle.Free();
            }
        }
    }

    private static bool TryUnprotectCurrentUser(byte[] encrypted, byte[] entropy, out byte[]? plaintext)
    {
        plaintext = null;
        var dataHandle = GCHandle.Alloc(encrypted, GCHandleType.Pinned);
        var entropyHandle = GCHandle.Alloc(entropy, GCHandleType.Pinned);
        var outBlob = default(DataBlob);
        try
        {
            var inBlob = new DataBlob
            {
                cbData = encrypted.Length,
                pbData = dataHandle.AddrOfPinnedObject(),
            };
            var entropyBlob = new DataBlob
            {
                cbData = entropy.Length,
                pbData = entropyHandle.AddrOfPinnedObject(),
            };

            if (!CryptUnprotectData(
                ref inBlob,
                ppszDataDescr: IntPtr.Zero,
                ref entropyBlob,
                pvReserved: IntPtr.Zero,
                pPromptStruct: IntPtr.Zero,
                dwFlags: CryptProtectUiForbidden,
                out outBlob))
            {
                return false;
            }

            if (outBlob.cbData is <= 0 or > MaxFileBytes)
            {
                return false;
            }

            var decoded = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, decoded, 0, outBlob.cbData);
            plaintext = decoded;
            return true;
        }
        finally
        {
            if (outBlob.pbData != IntPtr.Zero)
            {
                for (var i = 0; i < outBlob.cbData; i++)
                {
                    Marshal.WriteByte(outBlob.pbData, i, 0);
                }

                _ = LocalFree(outBlob.pbData);
            }

            if (entropyHandle.IsAllocated)
            {
                entropyHandle.Free();
            }

            if (dataHandle.IsAllocated)
            {
                dataHandle.Free();
            }
        }
    }

    private sealed record StoredPayload(
        int SchemaVersion,
        bool Enabled,
        string? EndpointBaseUrl,
        string? ProviderName,
        string? ApiKey);

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn,
        string? szDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn,
        IntPtr ppszDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);
}
