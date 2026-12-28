using System.Runtime.InteropServices;
using System.Text;
using OpenPCManager.Core.Uninstall;

namespace OpenPCManager.Windows;

/// <summary>
/// Read-only detector that analyzes desktop uninstall entries for missing uninstaller executables,
/// missing install directories, invalid uninstall commands, and optional offline Authenticode status.
/// Never deletes registry keys or files.
/// </summary>
public sealed class ZombieUninstallerDetector : IZombieUninstallerDetector
{
    private readonly Func<string, bool> _fileExists;
    private readonly Func<string, bool> _directoryExists;
    private readonly Func<string, string?> _expandEnv;
    private readonly string _systemDirectory;
    private readonly Func<string, AuthenticodeStatus> _signatureChecker;

    public ZombieUninstallerDetector(
        Func<string, bool>? fileExists = null,
        Func<string, bool>? directoryExists = null,
        Func<string, string?>? expandEnv = null,
        string? systemDirectory = null,
        Func<string, AuthenticodeStatus>? signatureChecker = null)
    {
        _fileExists = fileExists ?? SafeFileExists;
        _directoryExists = directoryExists ?? SafeDirectoryExists;
        _expandEnv = expandEnv ?? Environment.ExpandEnvironmentVariables;
        _systemDirectory = systemDirectory ?? Environment.SystemDirectory;
        _signatureChecker = signatureChecker ?? AuthenticodeHelper.VerifyFile;
    }

    public IReadOnlyList<ZombieUninstallEntry> Detect(
        IReadOnlyList<InstalledSoftware> entries,
        bool checkSignatures = false,
        CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var findings = new List<ZombieUninstallEntry>();

        foreach (var entry in entries)
        {
            cancel.ThrowIfCancellationRequested();

            if (entry.Kind != AppInstallKind.Desktop || entry.IsProtected)
            {
                continue;
            }

            var reason = ZombieReason.None;
            var details = new List<string>(3);
            var sigStatus = AuthenticodeStatus.NotChecked;

            // 1. Check InstallLocation existence for local absolute paths.
            if (!string.IsNullOrWhiteSpace(entry.InstallLocation))
            {
                var expandedDir = _expandEnv(entry.InstallLocation.Trim());
                if (IsLocalAbsolutePath(expandedDir) && !_directoryExists(expandedDir!))
                {
                    reason |= ZombieReason.MissingInstallLocation;
                    details.Add($"Install folder not found: {expandedDir}");
                }
            }

            // 2. Validate UninstallCommand and detect missing uninstaller executable.
            var parsedOk = UninstallPolicy.TryParseDesktopUninstallCommand(
                entry.UninstallCommand,
                _fileExists,
                _expandEnv,
                _systemDirectory,
                out var spec);

            if (!parsedOk || spec is null)
            {
                var candidateExe = TryExtractCandidateExePath(entry.UninstallCommand, _expandEnv);
                if (candidateExe is not null && !_fileExists(candidateExe))
                {
                    reason |= ZombieReason.MissingUninstaller;
                    details.Add($"Uninstaller not found: {candidateExe}");
                }
                else
                {
                    reason |= ZombieReason.InvalidUninstallCommand;
                    details.Add("Uninstall command could not be validated.");
                }
            }
            else if (checkSignatures && !spec.IsMsi)
            {
                // 3. Optional offline Authenticode verification for non-MSI vendor uninstallers.
                sigStatus = _signatureChecker(spec.FilePath);
                if (sigStatus is AuthenticodeStatus.Unsigned or AuthenticodeStatus.Untrusted)
                {
                    reason |= ZombieReason.UnsignedOrUntrustedBinary;
                    details.Add($"Uninstaller signature status: {sigStatus}.");
                }
            }

            if (reason == ZombieReason.None)
            {
                continue;
            }

            findings.Add(new ZombieUninstallEntry(
                RegistryKeyPath: FormatRegistryKeyPath(entry.Scope, entry.RegistryKeyName),
                Scope: entry.Scope,
                DisplayName: entry.Name,
                Publisher: entry.Publisher,
                Version: entry.Version,
                InstallLocation: entry.InstallLocation,
                UninstallString: entry.UninstallCommand,
                SignatureStatus: sigStatus,
                Reason: reason,
                Detail: string.Join(" ", details)));
        }

        return findings;
    }

    internal static string FormatRegistryKeyPath(AppRegistryScope scope, string? keyName)
    {
        var basePath = scope switch
        {
            AppRegistryScope.CurrentUser => @"HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall",
            AppRegistryScope.LocalMachine64 => @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            AppRegistryScope.LocalMachine32 => @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
            AppRegistryScope.StoreCurrentUser => @"HKCU\Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages",
            _ => "",
        };

        return string.IsNullOrWhiteSpace(keyName) ? basePath : $"{basePath}\\{keyName}";
    }

    private static string? TryExtractCandidateExePath(string? rawCommand, Func<string, string?> expandEnv)
    {
        if (string.IsNullOrWhiteSpace(rawCommand))
        {
            return null;
        }

        var trimmed = rawCommand.Trim();
        if (trimmed.Any(char.IsControl))
        {
            return null;
        }

        string candidate;
        if (trimmed.StartsWith('"'))
        {
            var close = trimmed.IndexOf('"', 1);
            if (close <= 1)
            {
                return null;
            }

            candidate = trimmed[1..close].Trim();
        }
        else
        {
            var idx = 0;
            var found = -1;
            while (idx < trimmed.Length)
            {
                var pos = trimmed.IndexOf(".exe", idx, StringComparison.OrdinalIgnoreCase);
                if (pos < 0)
                {
                    break;
                }

                var end = pos + 4;
                if (end == trimmed.Length || char.IsWhiteSpace(trimmed[end]))
                {
                    found = pos;
                    break;
                }

                idx = end;
            }

            if (found < 0)
            {
                return null;
            }

            candidate = trimmed[..(found + 4)].Trim();
        }

        var expanded = expandEnv(candidate);
        if (!IsLocalAbsolutePath(expanded) || !expanded!.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var fileName = Path.GetFileName(expanded);
        if (fileName.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return expanded;
    }

    private static bool IsLocalAbsolutePath(string? path) =>
        !string.IsNullOrWhiteSpace(path)
        && !path.Contains('%')
        && !path.StartsWith(@"\\", StringComparison.Ordinal)
        && !path.StartsWith("//", StringComparison.Ordinal)
        && Path.IsPathFullyQualified(path)
        && !(Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.IsUnc);

    private static bool SafeFileExists(string path)
    {
        try
        {
            return File.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static bool SafeDirectoryExists(string path)
    {
        try
        {
            return Directory.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}

/// <summary>
/// Offline, read-only Authenticode verification helper using Win32 <c>WinVerifyTrust</c>.
/// Sets <c>WTD_REVOKE_NONE</c> and <c>WTD_CACHE_ONLY_URL_RETRIEVAL</c> so verification never triggers network calls.
/// </summary>
internal static class AuthenticodeHelper
{
    private static readonly Guid WintrustActionGenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    private const uint WtdUiNone = 2;
    private const uint WtdRevokeNone = 0;
    private const uint WtdChoiceFile = 1;
    private const uint WtdStateActionVerify = 1;
    private const uint WtdStateActionClose = 2;
    private const uint WtdCacheOnlyUrlRetrieval = 0x00001000;
    private const uint CertNameSimpleDisplayType = 4;

    private const int TrustENoSignature = unchecked((int)0x800B0100);
    private const int TrustEProviderUnknown = unchecked((int)0x800B0001);
    private const int TrustESubjectFormUnknown = unchecked((int)0x800B0003);

    public static AuthenticodeStatus VerifyFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return AuthenticodeStatus.Unavailable;
        }

        var fileInfo = new WintrustFileInfo
        {
            StructSize = (uint)Marshal.SizeOf<WintrustFileInfo>(),
            FilePath = filePath,
            FileHandle = IntPtr.Zero,
            KnownSubject = IntPtr.Zero,
        };

        var fileInfoPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WintrustFileInfo>());
        try
        {
            Marshal.StructureToPtr(fileInfo, fileInfoPtr, fDeleteOld: false);

            var data = new WintrustData
            {
                StructSize = (uint)Marshal.SizeOf<WintrustData>(),
                UiChoice = WtdUiNone,
                RevocationChecks = WtdRevokeNone,
                UnionChoice = WtdChoiceFile,
                FileInfoPtr = fileInfoPtr,
                StateAction = WtdStateActionVerify,
                ProvFlags = WtdCacheOnlyUrlRetrieval,
            };

            var action = WintrustActionGenericVerifyV2;
            var result = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            var isMicrosoft = false;
            try
            {
                if (result == 0 && data.StateData != IntPtr.Zero)
                {
                    isMicrosoft = IsMicrosoftSignedFromStateData(data.StateData);
                }
            }
            finally
            {
                data.StateAction = WtdStateActionClose;
                _ = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            }

            return result switch
            {
                0 => isMicrosoft ? AuthenticodeStatus.ValidMicrosoft : AuthenticodeStatus.Valid,
                TrustENoSignature => AuthenticodeStatus.Unsigned,
                TrustEProviderUnknown or TrustESubjectFormUnknown => AuthenticodeStatus.Unavailable,
                _ => AuthenticodeStatus.Untrusted,
            };
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or IOException or UnauthorizedAccessException)
        {
            return AuthenticodeStatus.Unavailable;
        }
        finally
        {
            Marshal.DestroyStructure<WintrustFileInfo>(fileInfoPtr);
            Marshal.FreeHGlobal(fileInfoPtr);
        }
    }

    private static bool IsMicrosoftSignedFromStateData(IntPtr stateData)
    {
        var provData = WTHelperProvDataFromStateData(stateData);
        if (provData == IntPtr.Zero)
        {
            return false;
        }

        var provSigner = WTHelperGetProvSignerFromChain(provData, idxSigner: 0, counterSigner: false, idxCounterSigner: 0);
        if (provSigner == IntPtr.Zero)
        {
            return false;
        }

        var provCert = WTHelperGetProvCertFromChain(provSigner, idxCert: 0);
        if (provCert == IntPtr.Zero)
        {
            return false;
        }

        // In CRYPT_PROVIDER_CERT, cbStruct is uint (4 bytes), padded on 64-bit before PCCERT_CONTEXT pCert.
        var certContextOffset = IntPtr.Size;
        var certContext = Marshal.ReadIntPtr(provCert, certContextOffset);
        if (certContext == IntPtr.Zero)
        {
            return false;
        }

        var subject = GetCertSimpleName(certContext);
        if (string.IsNullOrWhiteSpace(subject))
        {
            return false;
        }

        return subject.Equals("Microsoft Corporation", StringComparison.OrdinalIgnoreCase)
            || subject.Equals("Microsoft Windows", StringComparison.OrdinalIgnoreCase)
            || subject.StartsWith("Microsoft Windows ", StringComparison.OrdinalIgnoreCase)
            || subject.Equals("Microsoft Windows Publisher", StringComparison.OrdinalIgnoreCase);
    }

    private static string? GetCertSimpleName(IntPtr certContext)
    {
        var needed = CertGetNameStringW(certContext, CertNameSimpleDisplayType, 0, IntPtr.Zero, null, 0);
        if (needed <= 1)
        {
            return null;
        }

        var sb = new StringBuilder((int)needed);
        var copied = CertGetNameStringW(certContext, CertNameSimpleDisplayType, 0, IntPtr.Zero, sb, needed);
        return copied > 1 ? sb.ToString() : null;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WintrustFileInfo
    {
        public uint StructSize;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string FilePath;
        public IntPtr FileHandle;
        public IntPtr KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WintrustData
    {
        public uint StructSize;
        public IntPtr PolicyCallbackData;
        public IntPtr SipClientData;
        public uint UiChoice;
        public uint RevocationChecks;
        public uint UnionChoice;
        public IntPtr FileInfoPtr;
        public uint StateAction;
        public IntPtr StateData;
        public IntPtr UrlReference;
        public uint ProvFlags;
        public uint UiContext;
        public IntPtr SignatureSettings;
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid pgActionId, ref WintrustData pWvtData);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern IntPtr WTHelperProvDataFromStateData(IntPtr hStateData);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern IntPtr WTHelperGetProvSignerFromChain(
        IntPtr pProvData,
        uint idxSigner,
        [MarshalAs(UnmanagedType.Bool)] bool counterSigner,
        uint idxCounterSigner);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern IntPtr WTHelperGetProvCertFromChain(IntPtr pSgnr, uint idxCert);

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CertGetNameStringW(
        IntPtr pCertContext,
        uint dwType,
        uint dwFlags,
        IntPtr pvTypePara,
        StringBuilder? pszNameString,
        uint cchNameString);
}
