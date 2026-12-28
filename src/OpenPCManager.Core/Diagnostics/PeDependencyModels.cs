namespace OpenPCManager.Core.Diagnostics;

/// <summary>Target CPU architecture reported by a PE header (or <see cref="AnyCpu"/> for IL-only managed assemblies).</summary>
public enum PeArchitecture
{
    Unknown,
    X86,
    X64,
    Arm64,
    Arm,
    AnyCpu,
}

/// <summary>Kind of PE import table entry.</summary>
public enum PeDependencyKind
{
    NormalImport,
    DelayLoadImport,
}

/// <summary>Resolution status of an imported module relative to its owning PE image.</summary>
public enum PeDependencyStatus
{
    Resolved,
    VirtualApiSet,
    KnownDll,
    Missing,
    BitnessMismatch,
    Unknown,
}

/// <summary>Single imported DLL/module extracted from a PE Import or Delay-Load Import Directory Table.</summary>
public sealed record PeImportedModule(
    string Name,
    PeDependencyKind Kind,
    PeDependencyStatus Status,
    string? ResolvedPath,
    PeArchitecture? ResolvedArch,
    string? RuntimeHintId,
    IReadOnlyList<string> ImportedFunctions);

/// <summary>Read-only dependency analysis report for a PE32/PE32+ image.</summary>
public sealed record PeDependencyReport(
    string FilePath,
    bool IsValidPe,
    PeArchitecture Architecture,
    bool IsPe64,
    bool IsDotNetManaged,
    IReadOnlyList<PeImportedModule> Dependencies,
    IReadOnlyList<string> Warnings,
    string? Error = null);

/// <summary>Pure-managed read-only PE dependency analyzer.</summary>
public interface IPeDependencyAnalyzer
{
    PeDependencyReport Analyze(string filePath, IReadOnlyList<string>? additionalSearchDirectories = null);

    PeDependencyReport AnalyzeCancellable(
        string filePath,
        IReadOnlyList<string>? additionalSearchDirectories = null,
        CancellationToken cancel = default)
    {
        if (cancel.IsCancellationRequested)
        {
            return new PeDependencyReport(
                FilePath: filePath ?? string.Empty,
                IsValidPe: false,
                Architecture: PeArchitecture.Unknown,
                IsPe64: false,
                IsDotNetManaged: false,
                Dependencies: Array.Empty<PeImportedModule>(),
                Warnings: Array.Empty<string>(),
                Error: "Operation cancelled.");
        }

        return Analyze(filePath, additionalSearchDirectories);
    }

    PeDependencyReport AnalyzeBytes(ReadOnlySpan<byte> peBytes, string label, IReadOnlyList<string>? additionalSearchDirectories = null);
}
