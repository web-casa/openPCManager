namespace OpenPCManager.Core.Security;

/// <summary>Image File Execution Options (IFEO) Debugger hijacking/redirection entry.</summary>
public sealed record IfeoEntry(
    string ExecutableName,
    string DebuggerValue,
    bool IsWow6432,
    string RegistryPath);

/// <summary>Metadata-only audit record for a non-Microsoft Root CA certificate.</summary>
public sealed record RootCertAuditEntry(
    string StoreLocation,
    string Subject,
    string Issuer,
    string Thumbprint,
    string FriendlyName,
    DateTimeOffset NotBeforeUtc,
    DateTimeOffset NotAfterUtc,
    bool IsSelfSigned,
    bool IsExpired,
    bool IsMicrosoftIssued);

/// <summary>Read-only metadata extracted from a browser extension manifest.json file.</summary>
public sealed record BrowserExtensionEntry(
    string Browser,
    string ProfileName,
    string ExtensionId,
    string Version,
    string Name,
    IReadOnlyList<string> Permissions,
    string ManifestPath,
    bool IsManifestV2);

/// <summary>Read-only snapshot of Windows persistence surface indicators.</summary>
public sealed record PersistenceAuditSnapshot(
    DateTimeOffset ReadAtUtc,
    IReadOnlyList<IfeoEntry> IfeoEntries,
    bool IfeoReadable,
    IReadOnlyList<RootCertAuditEntry> RootCertificates,
    bool RootCertificatesReadable,
    IReadOnlyList<BrowserExtensionEntry> BrowserExtensions,
    bool BrowserExtensionsReadable,
    bool ExtensionsTruncated = false,
    string? Note = null);

/// <summary>100% read-only auditor for IFEO debuggers, non-Microsoft Root CA certificates, and browser extensions.</summary>
public interface IPersistenceAuditor
{
    Task<PersistenceAuditSnapshot> AuditAsync(int maxExtensions = 500, CancellationToken cancel = default);
}
