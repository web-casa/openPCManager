using System.Diagnostics;
using System.Security;
using OpenPCManager.Core.Tools;
using OpenPCManager.Core.Uninstall;

namespace OpenPCManager.Windows;

/// <summary>Read-only Authenticode and version metadata summary for a PE file.</summary>
public sealed record PeSignatureInfo(
    string FilePath,
    bool Exists,
    AuthenticodeStatus AuthenticodeStatus,
    bool IsMicrosoftSigned,
    string? CompanyName,
    string? ProductName,
    string? FileVersion,
    string? FileDescription,
    string? Error = null);

/// <summary>Read-only Authenticode and <see cref="FileVersionInfo"/> inspector for PE files.</summary>
public interface IPeSignatureInspector
{
    PeSignatureInfo Inspect(string filePath, CancellationToken cancel = default);
}

/// <summary>
/// Offline, read-only Authenticode and version metadata inspector reusing <see cref="AuthenticodeHelper.VerifyFile"/>
/// and <see cref="FileVersionInfo"/>. Never modifies files or triggers network calls.
/// </summary>
public sealed class PeSignatureInspector : IPeSignatureInspector
{
    private readonly Func<string, AuthenticodeStatus> _signatureChecker;

    public PeSignatureInspector(Func<string, AuthenticodeStatus>? signatureChecker = null)
    {
        _signatureChecker = signatureChecker ?? AuthenticodeHelper.VerifyFile;
    }

    public PeSignatureInfo Inspect(string filePath, CancellationToken cancel = default)
    {
        if (cancel.IsCancellationRequested)
        {
            return new PeSignatureInfo(
                FilePath: filePath ?? string.Empty,
                Exists: false,
                AuthenticodeStatus: AuthenticodeStatus.Unavailable,
                IsMicrosoftSigned: false,
                CompanyName: null,
                ProductName: null,
                FileVersion: null,
                FileDescription: null,
                Error: "Operation cancelled.");
        }

        if (!LocalFilePathGuard.TryValidateLocalRegularFile(filePath, out var fullPath, out var validationError))
        {
            return new PeSignatureInfo(
                FilePath: filePath ?? string.Empty,
                Exists: false,
                AuthenticodeStatus: AuthenticodeStatus.Unavailable,
                IsMicrosoftSigned: false,
                CompanyName: null,
                ProductName: null,
                FileVersion: null,
                FileDescription: null,
                Error: validationError);
        }

        if (cancel.IsCancellationRequested)
        {
            return new PeSignatureInfo(
                FilePath: fullPath,
                Exists: true,
                AuthenticodeStatus: AuthenticodeStatus.Unavailable,
                IsMicrosoftSigned: false,
                CompanyName: null,
                ProductName: null,
                FileVersion: null,
                FileDescription: null,
                Error: "Operation cancelled.");
        }

        AuthenticodeStatus status;
        string? error = null;
        try
        {
            status = _signatureChecker(fullPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or DllNotFoundException or EntryPointNotFoundException)
        {
            status = AuthenticodeStatus.Unavailable;
            error = $"Signature check failed: {ex.Message}";
        }

        string? companyName = null;
        string? productName = null;
        string? fileVersion = null;
        string? fileDescription = null;

        if (!cancel.IsCancellationRequested)
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(fullPath);
                companyName = NormalizeEmpty(info.CompanyName);
                productName = NormalizeEmpty(info.ProductName);
                fileVersion = NormalizeEmpty(info.FileVersion);
                fileDescription = NormalizeEmpty(info.FileDescription);
            }
            catch (Exception ex) when (ex is FileNotFoundException or IOException or UnauthorizedAccessException or SecurityException or ArgumentException)
            {
                error ??= $"Version info unavailable: {ex.Message}";
            }
        }

        return new PeSignatureInfo(
            FilePath: fullPath,
            Exists: true,
            AuthenticodeStatus: status,
            IsMicrosoftSigned: status == AuthenticodeStatus.ValidMicrosoft,
            CompanyName: companyName,
            ProductName: productName,
            FileVersion: fileVersion,
            FileDescription: fileDescription,
            Error: error);
    }

    private static string? NormalizeEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
