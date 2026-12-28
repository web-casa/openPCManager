using System.Security.Cryptography;
using OpenPCManager.Core.Uninstall;

namespace OpenPCManager.Core.Tools;

/// <summary>
/// Supported cryptographic hash algorithms for streaming file verification.
/// </summary>
public enum FileHashAlgorithm
{
    Sha256,
    Sha512,
    Md5,
}

/// <summary>
/// Outcome status of comparing a file's computed hash against an expected hex digest.
/// </summary>
public enum FileHashVerificationStatus
{
    Match,
    Mismatch,
    InvalidExpectedHash,
    FileNotFound,
    Error,
}

/// <summary>
/// Computed streaming hashes and optional offline Authenticode status for a file.
/// </summary>
public sealed record FileHashResult(
    string FilePath,
    long FileSizeBytes,
    string Sha256,
    string Sha512,
    string Md5,
    AuthenticodeStatus SignatureStatus,
    DateTimeOffset ComputedAtUtc)
{
    public string GetDigest(FileHashAlgorithm algorithm) => algorithm switch
    {
        FileHashAlgorithm.Sha256 => Sha256,
        FileHashAlgorithm.Sha512 => Sha512,
        FileHashAlgorithm.Md5 => Md5,
        _ => throw new ArgumentOutOfRangeException(nameof(algorithm), algorithm, "Unsupported hash algorithm."),
    };
}

/// <summary>
/// Result of verifying a file against a user-supplied expected hex digest using constant-time equality.
/// </summary>
public sealed record FileHashVerificationResult(
    FileHashVerificationStatus Status,
    FileHashAlgorithm? Algorithm,
    string? ExpectedHex,
    string? ActualHex,
    long FileSizeBytes,
    AuthenticodeStatus SignatureStatus,
    string? Detail = null);

/// <summary>
/// Pure helper methods for hex normalization, algorithm inference, and constant-time comparison.
/// </summary>
public static class FileHashPolicy
{
    public static string? NormalizeHex(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }

        var trimmed = input.Trim();
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[2..];
        }

        Span<char> buffer = trimmed.Length <= 256 ? stackalloc char[trimmed.Length] : new char[trimmed.Length];
        var len = 0;
        foreach (var ch in trimmed)
        {
            if (ch is ' ' or '\t' or '\r' or '\n' or '-' or ':')
            {
                continue;
            }

            if (Uri.IsHexDigit(ch))
            {
                buffer[len++] = char.ToLowerInvariant(ch);
            }
            else
            {
                return null;
            }
        }

        if (len == 0 || len % 2 != 0)
        {
            return null;
        }

        return new string(buffer[..len]);
    }

    public static bool TryInferAlgorithm(string normalizedHex, out FileHashAlgorithm algorithm)
    {
        switch (normalizedHex.Length)
        {
            case 32:
                algorithm = FileHashAlgorithm.Md5;
                return true;
            case 64:
                algorithm = FileHashAlgorithm.Sha256;
                return true;
            case 128:
                algorithm = FileHashAlgorithm.Sha512;
                return true;
            default:
                algorithm = default;
                return false;
        }
    }

    public static int ExpectedHexLength(FileHashAlgorithm algorithm) => algorithm switch
    {
        FileHashAlgorithm.Md5 => 32,
        FileHashAlgorithm.Sha256 => 64,
        FileHashAlgorithm.Sha512 => 128,
        _ => throw new ArgumentOutOfRangeException(nameof(algorithm), algorithm, "Unsupported hash algorithm."),
    };

    /// <summary>
    /// Compares two hex digests in constant time using <see cref="CryptographicOperations.FixedTimeEquals"/>.
    /// </summary>
    public static bool FixedTimeEqualsHex(string? actualHex, string? expectedHex)
    {
        var normActual = NormalizeHex(actualHex);
        var normExpected = NormalizeHex(expectedHex);
        if (normActual is null || normExpected is null || normActual.Length != normExpected.Length)
        {
            return false;
        }

        var actualBytes = Convert.FromHexString(normActual);
        var expectedBytes = Convert.FromHexString(normExpected);
        return CryptographicOperations.FixedTimeEquals(actualBytes, expectedBytes);
    }
}

/// <summary>
/// Streaming, cancellation-aware file hash computation and constant-time digest verification.
/// </summary>
public interface IFileHashVerifier
{
    Task<FileHashResult> ComputeAllAsync(
        string filePath,
        bool includeAuthenticode = false,
        CancellationToken cancellationToken = default);

    Task<FileHashVerificationResult> VerifyAsync(
        string filePath,
        string expectedHash,
        FileHashAlgorithm? algorithm = null,
        bool includeAuthenticode = false,
        CancellationToken cancellationToken = default);
}
