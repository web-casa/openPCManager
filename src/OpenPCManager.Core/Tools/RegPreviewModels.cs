namespace OpenPCManager.Core.Tools;

/// <summary>
/// Detected header format of a Windows Registry (<c>.reg</c>) file.
/// </summary>
public enum RegFileFormat
{
    Unknown,
    RegEdit4,
    Version500,
}

/// <summary>
/// Risk classification assigned to parsed <c>.reg</c> keys and values during read-only preview.
/// </summary>
public enum RegRiskLevel
{
    Low = 0,
    Medium = 1,
    High = 2,
}

/// <summary>
/// Registry value representation parsed from a <c>.reg</c> file.
/// </summary>
public enum RegValueKind
{
    Unknown,
    Delete,
    String,
    ExpandString,
    Binary,
    DWord,
    MultiString,
    QWord,
    None,
    OtherHex,
}

/// <summary>
/// Read-only preview representation of a single value line inside a <c>.reg</c> key section.
/// </summary>
public sealed record RegPreviewValue(
    string Name,
    bool IsDefault,
    RegValueKind Kind,
    string RawData,
    string DisplayData,
    bool IsDelete,
    RegRiskLevel RiskLevel,
    IReadOnlyList<string> RiskReasons);

/// <summary>
/// Read-only preview representation of a single key section inside a <c>.reg</c> file.
/// </summary>
public sealed record RegPreviewKey(
    string Path,
    bool IsDelete,
    RegRiskLevel RiskLevel,
    IReadOnlyList<string> RiskReasons,
    IReadOnlyList<RegPreviewValue> Values);

/// <summary>
/// Structured read-only tree produced by <see cref="RegFileParser"/>.
/// </summary>
public sealed record RegPreviewDocument(
    RegFileFormat Format,
    string Header,
    IReadOnlyList<RegPreviewKey> Keys,
    IReadOnlyList<string> Warnings,
    RegRiskLevel HighestRisk,
    long SourceByteLength,
    string? SourcePath = null)
{
    public int KeyCount => Keys.Count;
    public int ValueCount => Keys.Sum(k => k.Values.Count);
    public int DeleteKeyCount => Keys.Count(k => k.IsDelete);
    public int DeleteValueCount => Keys.Sum(k => k.Values.Count(v => v.IsDelete));
}

/// <summary>
/// Result of parsing a <c>.reg</c> file or buffer without modifying the Windows registry.
/// </summary>
public sealed record RegParseResult(
    bool Succeeded,
    RegPreviewDocument? Document,
    string? Error = null);
