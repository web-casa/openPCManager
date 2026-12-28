using System.Buffers;
using System.Security.Cryptography;
using OpenPCManager.Core.Tools;
using OpenPCManager.Core.Uninstall;

namespace OpenPCManager.Windows;

/// <summary>
/// Streaming, cancellation-aware file hash verifier computing SHA-256, SHA-512, and MD5 in a
/// single buffered pass without loading the file into memory. Optionally performs offline
/// Authenticode signature checks via <see cref="AuthenticodeHelper.VerifyFile"/>.
/// </summary>
public sealed class FileHashVerifier : IFileHashVerifier
{
    public const int BufferSize = 64 * 1024;

    private readonly Func<string, AuthenticodeStatus> _signatureChecker;
    private readonly Func<DateTimeOffset> _clock;

    public FileHashVerifier(
        Func<string, AuthenticodeStatus>? signatureChecker = null,
        Func<DateTimeOffset>? clock = null)
    {
        _signatureChecker = signatureChecker ?? AuthenticodeHelper.VerifyFile;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<FileHashResult> ComputeAllAsync(
        string filePath,
        bool includeAuthenticode = false,
        CancellationToken cancellationToken = default)
    {
        if (!LocalFilePathGuard.TryValidateLocalRegularFile(filePath, out var validatedPath, out var validationError))
        {
            throw new IOException(validationError);
        }

        cancellationToken.ThrowIfCancellationRequested();

        using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var sha512 = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);

        long totalBytes = 0;
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            await using var stream = new FileStream(
                validatedPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: BufferSize,
                options: FileOptions.Asynchronous | FileOptions.SequentialScan);

            while (true)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(0, BufferSize), cancellationToken)
                    .ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                var chunk = buffer.AsSpan(0, read);
                sha256.AppendData(chunk);
                sha512.AppendData(chunk);
                md5.AppendData(chunk);
                totalBytes += read;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: false);
        }

        cancellationToken.ThrowIfCancellationRequested();

        var signatureStatus = includeAuthenticode
            ? SafeCheckAuthenticode(validatedPath)
            : AuthenticodeStatus.NotChecked;

        return new FileHashResult(
            FilePath: validatedPath,
            FileSizeBytes: totalBytes,
            Sha256: Convert.ToHexStringLower(sha256.GetHashAndReset()),
            Sha512: Convert.ToHexStringLower(sha512.GetHashAndReset()),
            Md5: Convert.ToHexStringLower(md5.GetHashAndReset()),
            SignatureStatus: signatureStatus,
            ComputedAtUtc: _clock().ToUniversalTime());
    }

    public async Task<string> ComputeSingleAsync(
        string filePath,
        FileHashAlgorithm algorithm,
        CancellationToken cancellationToken = default)
    {
        if (!LocalFilePathGuard.TryValidateLocalRegularFile(filePath, out var validatedPath, out var validationError))
        {
            throw new IOException(validationError);
        }

        cancellationToken.ThrowIfCancellationRequested();

        var algName = algorithm switch
        {
            FileHashAlgorithm.Sha256 => HashAlgorithmName.SHA256,
            FileHashAlgorithm.Sha512 => HashAlgorithmName.SHA512,
            FileHashAlgorithm.Md5 => HashAlgorithmName.MD5,
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm), algorithm, "Unsupported hash algorithm."),
        };

        using var hasher = IncrementalHash.CreateHash(algName);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            await using var stream = new FileStream(
                validatedPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: BufferSize,
                options: FileOptions.Asynchronous | FileOptions.SequentialScan);

            while (true)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(0, BufferSize), cancellationToken)
                    .ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                hasher.AppendData(buffer.AsSpan(0, read));
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: false);
        }

        return Convert.ToHexStringLower(hasher.GetHashAndReset());
    }

    public async Task<FileHashVerificationResult> VerifyAsync(
        string filePath,
        string expectedHash,
        FileHashAlgorithm? algorithm = null,
        bool includeAuthenticode = false,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var normalizedExpected = FileHashPolicy.NormalizeHex(expectedHash);
        if (normalizedExpected is null)
        {
            return new FileHashVerificationResult(
                FileHashVerificationStatus.InvalidExpectedHash,
                algorithm,
                ExpectedHex: null,
                ActualHex: null,
                FileSizeBytes: 0,
                SignatureStatus: AuthenticodeStatus.NotChecked,
                Detail: "Expected hash is not valid hexadecimal text.");
        }

        FileHashAlgorithm resolvedAlgorithm;
        if (algorithm.HasValue)
        {
            resolvedAlgorithm = algorithm.Value;
            var expectedLen = FileHashPolicy.ExpectedHexLength(resolvedAlgorithm);
            if (normalizedExpected.Length != expectedLen)
            {
                return new FileHashVerificationResult(
                    FileHashVerificationStatus.InvalidExpectedHash,
                    resolvedAlgorithm,
                    ExpectedHex: normalizedExpected,
                    ActualHex: null,
                    FileSizeBytes: 0,
                    SignatureStatus: AuthenticodeStatus.NotChecked,
                    Detail: $"Expected {expectedLen} hex characters for {resolvedAlgorithm}, got {normalizedExpected.Length}.");
            }
        }
        else if (!FileHashPolicy.TryInferAlgorithm(normalizedExpected, out resolvedAlgorithm))
        {
            return new FileHashVerificationResult(
                FileHashVerificationStatus.InvalidExpectedHash,
                Algorithm: null,
                ExpectedHex: normalizedExpected,
                ActualHex: null,
                FileSizeBytes: 0,
                SignatureStatus: AuthenticodeStatus.NotChecked,
                Detail: $"Cannot infer algorithm from {normalizedExpected.Length} hex characters (expected 32, 64, or 128).");
        }

        if (!LocalFilePathGuard.TryValidateLocalRegularFile(filePath, out var validatedPath, out var validationError))
        {
            return new FileHashVerificationResult(
                FileHashVerificationStatus.FileNotFound,
                resolvedAlgorithm,
                ExpectedHex: normalizedExpected,
                ActualHex: null,
                FileSizeBytes: 0,
                SignatureStatus: AuthenticodeStatus.Unavailable,
                Detail: validationError);
        }

        try
        {
            var computed = await ComputeAllAsync(validatedPath, includeAuthenticode, cancellationToken)
                .ConfigureAwait(false);
            var actualHex = computed.GetDigest(resolvedAlgorithm);
            var matched = FileHashPolicy.FixedTimeEqualsHex(actualHex, normalizedExpected);

            return new FileHashVerificationResult(
                matched ? FileHashVerificationStatus.Match : FileHashVerificationStatus.Mismatch,
                resolvedAlgorithm,
                normalizedExpected,
                actualHex,
                computed.FileSizeBytes,
                computed.SignatureStatus);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new FileHashVerificationResult(
                FileHashVerificationStatus.Error,
                resolvedAlgorithm,
                normalizedExpected,
                ActualHex: null,
                FileSizeBytes: 0,
                SignatureStatus: AuthenticodeStatus.Unavailable,
                Detail: ex.Message);
        }
    }

    private AuthenticodeStatus SafeCheckAuthenticode(string filePath)
    {
        try
        {
            return _signatureChecker(filePath);
        }
        catch (Exception)
        {
            return AuthenticodeStatus.Unavailable;
        }
    }
}
