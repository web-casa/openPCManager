using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Text;
using OpenPCManager.Core.Tools;

namespace OpenPCManager.Core.Diagnostics;

/// <summary>
/// Pure-managed, read-only PE32/PE32+ dependency analyzer built on <see cref="PEReader"/>.
/// Streams PE headers and bounded import/delay-import tables directly from disk without
/// allocating the entire image into memory. Parses normal imports, delay-load imports,
/// CLI/CorHeader presence, API-Set virtual DLLs, common Windows KnownDLLs, and
/// <c>0xc000007b</c> bitness mismatches without native P/Invoke or extra packages.
/// </summary>
public sealed class PeDependencyAnalyzer : IPeDependencyAnalyzer
{
    /// <summary>Maximum file size accepted by <see cref="Analyze"/> to avoid unbounded I/O.</summary>
    public const long MaxFileSizeBytes = 256L * 1024 * 1024;

    /// <summary>Maximum number of import descriptors parsed per table (normal or delay-load).</summary>
    public const int MaxImportedModulesPerTable = 512;

    /// <summary>Maximum number of imported function names captured per module.</summary>
    public const int MaxFunctionsPerModule = 128;

    /// <summary>Maximum length of a null-terminated ASCII DLL or function name read from the PE image.</summary>
    private const int MaxAsciiStringLength = 512;

    private const int ImportDescriptorSize = 20;
    private const int DelayImportDescriptorSize = 32;
    private const uint DelayLoadAttributeRva = 0x1;

    private static readonly HashSet<string> KnownDlls = new(StringComparer.OrdinalIgnoreCase)
    {
        "advapi32.dll",
        "bcrypt.dll",
        "bcryptprimitives.dll",
        "cfgmgr32.dll",
        "clbcatq.dll",
        "combase.dll",
        "comctl32.dll",
        "comdlg32.dll",
        "crypt32.dll",
        "difxapi.dll",
        "gdi32.dll",
        "gdi32full.dll",
        "imagehlp.dll",
        "imm32.dll",
        "kernel32.dll",
        "kernelbase.dll",
        "lpk.dll",
        "msctf.dll",
        "msvcrt.dll",
        "normaliz.dll",
        "nsi.dll",
        "ntdll.dll",
        "ole32.dll",
        "oleaut32.dll",
        "psapi.dll",
        "rpcrt4.dll",
        "sechost.dll",
        "setupapi.dll",
        "shell32.dll",
        "shlwapi.dll",
        "ucrtbase.dll",
        "user32.dll",
        "usp10.dll",
        "version.dll",
        "win32u.dll",
        "winmm.dll",
        "wldap32.dll",
        "wow64.dll",
        "wow64cpu.dll",
        "wow64win.dll",
        "ws2_32.dll",
    };

    public PeDependencyReport Analyze(string filePath, IReadOnlyList<string>? additionalSearchDirectories = null) =>
        AnalyzeCancellable(filePath, additionalSearchDirectories, CancellationToken.None);

    public PeDependencyReport AnalyzeCancellable(
        string filePath,
        IReadOnlyList<string>? additionalSearchDirectories = null,
        CancellationToken cancel = default)
    {
        if (cancel.IsCancellationRequested)
        {
            return InvalidReport(filePath ?? string.Empty, "Operation cancelled.");
        }

        if (!LocalFilePathGuard.TryValidateLocalRegularFile(filePath, out var fullPath, out var validationError))
        {
            return InvalidReport(filePath ?? string.Empty, validationError);
        }

        if (cancel.IsCancellationRequested)
        {
            return InvalidReport(fullPath, "Operation cancelled.");
        }

        try
        {
            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var imageLength = stream.Length;
            if (imageLength > MaxFileSizeBytes)
            {
                return InvalidReport(fullPath, $"File exceeds maximum supported size ({MaxFileSizeBytes} bytes).");
            }

            if (imageLength == 0)
            {
                return InvalidReport(fullPath, "File is empty.");
            }

            PEHeaders headers;
            using (var reader = new PEReader(stream, PEStreamOptions.LeaveOpen))
            {
                headers = reader.PEHeaders;
            }

            if (cancel.IsCancellationRequested)
            {
                return InvalidReport(fullPath, "Operation cancelled.");
            }

            var searchDirs = BuildSearchDirectories(Path.GetDirectoryName(fullPath), additionalSearchDirectories);
            var image = PeImageAccessor.FromStream(stream, imageLength, headers);
            return AnalyzeHeaders(headers, image, fullPath, searchDirs, cancel);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return InvalidReport(fullPath, $"Unable to read file: {ex.Message}");
        }
        catch (Exception ex) when (ex is BadImageFormatException or InvalidOperationException or ArgumentException or IndexOutOfRangeException)
        {
            return InvalidReport(fullPath, $"Invalid or malformed PE image: {ex.Message}");
        }
    }

    public PeDependencyReport AnalyzeBytes(ReadOnlySpan<byte> peBytes, string label, IReadOnlyList<string>? additionalSearchDirectories = null)
    {
        var safeLabel = label ?? string.Empty;
        if (peBytes.IsEmpty)
        {
            return InvalidReport(safeLabel, "PE byte buffer is empty.");
        }

        var copy = peBytes.ToArray();
        var searchDirs = BuildSearchDirectories(ownerDirectory: null, additionalSearchDirectories);
        try
        {
            var immutable = ImmutableCollectionsMarshal.AsImmutableArray(copy);
            using var reader = new PEReader(immutable);
            var headers = reader.PEHeaders;
            var image = PeImageAccessor.FromBytes(copy, headers);
            return AnalyzeHeaders(headers, image, safeLabel, searchDirs, CancellationToken.None);
        }
        catch (Exception ex) when (ex is BadImageFormatException or InvalidOperationException or ArgumentException or IndexOutOfRangeException)
        {
            return InvalidReport(safeLabel, $"Invalid or malformed PE image: {ex.Message}");
        }
    }

    private static PeDependencyReport AnalyzeHeaders(
        PEHeaders headers,
        PeImageAccessor image,
        string label,
        IReadOnlyList<string> searchDirs,
        CancellationToken cancel)
    {
        var warnings = new List<string>();
        var dependencies = new List<PeImportedModule>();

        if (headers.PEHeader is null)
        {
            return InvalidReport(label, "Missing PE optional header.");
        }

        var isPe64 = headers.PEHeader.Magic == PEMagic.PE32Plus;
        if (headers.PEHeader.Magic is not (PEMagic.PE32 or PEMagic.PE32Plus))
        {
            return InvalidReport(label, $"Unsupported PE optional header magic: 0x{(ushort)headers.PEHeader.Magic:X4}.");
        }

        CorHeader? corHeader = null;
        if (headers.PEHeader.CorHeaderTableDirectory.Size > 0)
        {
            try
            {
                corHeader = headers.CorHeader;
            }
            catch (Exception ex) when (ex is BadImageFormatException or InvalidOperationException)
            {
                warnings.Add($"Corrupt CLI/COR header ignored: {ex.Message}");
            }
        }

        var isDotNetManaged = corHeader is not null;
        var architecture = MapArchitecture(headers.CoffHeader.Machine, corHeader);

        var normalDir = headers.PEHeader.ImportTableDirectory;
        if (normalDir.RelativeVirtualAddress > 0 && normalDir.Size > 0)
        {
            if (!ParseNormalImports(image, normalDir, isPe64, architecture, searchDirs, dependencies, warnings, cancel))
            {
                return InvalidReport(label, "Operation cancelled.");
            }
        }

        var delayDir = headers.PEHeader.DelayImportTableDirectory;
        if (delayDir.RelativeVirtualAddress > 0 && delayDir.Size > 0)
        {
            if (!ParseDelayImports(image, delayDir, headers.PEHeader.ImageBase, isPe64, architecture, searchDirs, dependencies, warnings, cancel))
            {
                return InvalidReport(label, "Operation cancelled.");
            }
        }

        return new PeDependencyReport(
            FilePath: label,
            IsValidPe: true,
            Architecture: architecture,
            IsPe64: isPe64,
            IsDotNetManaged: isDotNetManaged,
            Dependencies: dependencies,
            Warnings: warnings,
            Error: null);
    }

    private static bool ParseNormalImports(
        PeImageAccessor image,
        DirectoryEntry importDir,
        bool isPe64,
        PeArchitecture rootArch,
        IReadOnlyList<string> searchDirs,
        List<PeImportedModule> dependencies,
        List<string> warnings,
        CancellationToken cancel)
    {
        var baseRva = unchecked((uint)importDir.RelativeVirtualAddress);
        var seenModuleKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenDescriptorRvas = new HashSet<uint>();
        Span<byte> desc = stackalloc byte[ImportDescriptorSize];

        for (var i = 0; i < MaxImportedModulesPerTable; i++)
        {
            if (cancel.IsCancellationRequested)
            {
                return false;
            }

            var descriptorOffsetLong = (long)baseRva + (long)i * ImportDescriptorSize;
            if (descriptorOffsetLong < 0 || descriptorOffsetLong > uint.MaxValue)
            {
                warnings.Add("Normal import descriptor table RVA overflowed 32-bit range.");
                break;
            }

            var descriptorRva = (uint)descriptorOffsetLong;
            if (!seenDescriptorRvas.Add(descriptorRva))
            {
                warnings.Add("Cycle detected in normal import descriptor table.");
                break;
            }

            if (!image.TryReadBytes(descriptorRva, desc))
            {
                warnings.Add($"Normal import descriptor at RVA 0x{descriptorRva:X} is out of bounds.");
                break;
            }

            var originalFirstThunk = BinaryPrimitives.ReadUInt32LittleEndian(desc.Slice(0, 4));
            var nameRva = BinaryPrimitives.ReadUInt32LittleEndian(desc.Slice(12, 4));
            var firstThunk = BinaryPrimitives.ReadUInt32LittleEndian(desc.Slice(16, 4));

            if (originalFirstThunk == 0 && nameRva == 0 && firstThunk == 0)
            {
                break;
            }

            if (nameRva == 0)
            {
                warnings.Add($"Normal import descriptor #{i} has a zero name RVA.");
                continue;
            }

            if (!image.TryReadNullTerminatedAscii(nameRva, out var dllName, out var nameTruncated) || string.IsNullOrWhiteSpace(dllName))
            {
                warnings.Add($"Normal import descriptor #{i} name at RVA 0x{nameRva:X} could not be read.");
                continue;
            }

            if (nameTruncated)
            {
                warnings.Add($"Normal import module name '{dllName}' exceeded {MaxAsciiStringLength} bytes and was truncated.");
            }

            if (!seenModuleKeys.Add(dllName))
            {
                continue;
            }

            IReadOnlyList<string> functions;
            var lookupRva = originalFirstThunk != 0 ? originalFirstThunk : firstThunk;
            if (lookupRva != 0)
            {
                if (!TryReadImportFunctions(image, lookupRva, isPe64, dllName, "normal", warnings, cancel, out functions))
                {
                    return false;
                }
            }
            else
            {
                functions = Array.Empty<string>();
            }

            if (!TryResolveModule(dllName, PeDependencyKind.NormalImport, rootArch, searchDirs, functions, warnings, cancel, out var resolved))
            {
                return false;
            }

            dependencies.Add(resolved);

            if (i == MaxImportedModulesPerTable - 1)
            {
                warnings.Add($"Normal import table reached the maximum cap of {MaxImportedModulesPerTable} modules.");
            }
        }

        return true;
    }

    private static bool ParseDelayImports(
        PeImageAccessor image,
        DirectoryEntry delayDir,
        ulong imageBase,
        bool isPe64,
        PeArchitecture rootArch,
        IReadOnlyList<string> searchDirs,
        List<PeImportedModule> dependencies,
        List<string> warnings,
        CancellationToken cancel)
    {
        var baseRva = unchecked((uint)delayDir.RelativeVirtualAddress);
        var seenModuleKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenDescriptorRvas = new HashSet<uint>();
        Span<byte> desc = stackalloc byte[DelayImportDescriptorSize];

        for (var i = 0; i < MaxImportedModulesPerTable; i++)
        {
            if (cancel.IsCancellationRequested)
            {
                return false;
            }

            var descriptorOffsetLong = (long)baseRva + (long)i * DelayImportDescriptorSize;
            if (descriptorOffsetLong < 0 || descriptorOffsetLong > uint.MaxValue)
            {
                warnings.Add("Delay-load import descriptor table RVA overflowed 32-bit range.");
                break;
            }

            var descriptorRva = (uint)descriptorOffsetLong;
            if (!seenDescriptorRvas.Add(descriptorRva))
            {
                warnings.Add("Cycle detected in delay-load import descriptor table.");
                break;
            }

            if (!image.TryReadBytes(descriptorRva, desc))
            {
                warnings.Add($"Delay-load import descriptor at RVA 0x{descriptorRva:X} is out of bounds.");
                break;
            }

            var attributes = BinaryPrimitives.ReadUInt32LittleEndian(desc.Slice(0, 4));
            var rawNameAddr = BinaryPrimitives.ReadUInt32LittleEndian(desc.Slice(4, 4));
            var rawIntAddr = BinaryPrimitives.ReadUInt32LittleEndian(desc.Slice(16, 4));

            if (rawNameAddr == 0)
            {
                break;
            }

            var isRva = (attributes & DelayLoadAttributeRva) != 0;
            if (!TryNormalizeDelayAddress(rawNameAddr, isRva, imageBase, out var nameRva))
            {
                warnings.Add($"Delay-load import descriptor #{i} uses an unsupported non-RVA name address (0x{rawNameAddr:X}).");
                continue;
            }

            if (!image.TryReadNullTerminatedAscii(nameRva, out var dllName, out var nameTruncated) || string.IsNullOrWhiteSpace(dllName))
            {
                warnings.Add($"Delay-load import descriptor #{i} name at RVA 0x{nameRva:X} could not be read.");
                continue;
            }

            if (nameTruncated)
            {
                warnings.Add($"Delay-load import module name '{dllName}' exceeded {MaxAsciiStringLength} bytes and was truncated.");
            }

            if (!seenModuleKeys.Add(dllName))
            {
                continue;
            }

            IReadOnlyList<string> functions = Array.Empty<string>();
            if (rawIntAddr != 0)
            {
                if (TryNormalizeDelayAddress(rawIntAddr, isRva, imageBase, out var intRva))
                {
                    if (!TryReadImportFunctions(image, intRva, isPe64, dllName, "delay-load", warnings, cancel, out functions))
                    {
                        return false;
                    }
                }
                else
                {
                    warnings.Add($"Delay-load module '{dllName}' INT address (0x{rawIntAddr:X}) could not be normalized to an RVA.");
                }
            }

            if (!TryResolveModule(dllName, PeDependencyKind.DelayLoadImport, rootArch, searchDirs, functions, warnings, cancel, out var resolved))
            {
                return false;
            }

            dependencies.Add(resolved);

            if (i == MaxImportedModulesPerTable - 1)
            {
                warnings.Add($"Delay-load import table reached the maximum cap of {MaxImportedModulesPerTable} modules.");
            }
        }

        return true;
    }

    private static bool TryNormalizeDelayAddress(uint rawAddress, bool isRva, ulong imageBase, out uint rva)
    {
        if (isRva)
        {
            rva = rawAddress;
            return true;
        }

        if (rawAddress >= imageBase && rawAddress - imageBase <= uint.MaxValue)
        {
            rva = (uint)(rawAddress - imageBase);
            return true;
        }

        rva = 0;
        return false;
    }

    private static bool TryReadImportFunctions(
        PeImageAccessor image,
        uint tableRva,
        bool isPe64,
        string dllName,
        string tableKind,
        List<string> warnings,
        CancellationToken cancel,
        out IReadOnlyList<string> result)
    {
        var functions = new List<string>();
        var entrySize = isPe64 ? 8 : 4;
        var seenEntryRvas = new HashSet<uint>();
        Span<byte> entryBytes = stackalloc byte[8];
        var entrySlice = entryBytes.Slice(0, entrySize);

        for (var i = 0; i < MaxFunctionsPerModule; i++)
        {
            if (cancel.IsCancellationRequested)
            {
                result = Array.Empty<string>();
                return false;
            }

            var entryRvaLong = (long)tableRva + (long)i * entrySize;
            if (entryRvaLong < 0 || entryRvaLong > uint.MaxValue)
            {
                warnings.Add($"Import lookup table for '{dllName}' ({tableKind}) overflowed 32-bit RVA range.");
                break;
            }

            var entryRva = (uint)entryRvaLong;
            if (!seenEntryRvas.Add(entryRva))
            {
                warnings.Add($"Cycle detected in import lookup table for '{dllName}' ({tableKind}).");
                break;
            }

            if (!image.TryReadBytes(entryRva, entrySlice))
            {
                warnings.Add($"Import lookup entry #{i} for '{dllName}' ({tableKind}) at RVA 0x{entryRva:X} is out of bounds.");
                break;
            }

            if (isPe64)
            {
                var raw = BinaryPrimitives.ReadUInt64LittleEndian(entrySlice);
                if (raw == 0)
                {
                    break;
                }

                if ((raw & 0x8000_0000_0000_0000ul) != 0)
                {
                    functions.Add($"Ordinal#{raw & 0xFFFFul}");
                }
                else
                {
                    var hintNameRva = raw & 0x7FFF_FFFFul;
                    if (hintNameRva > uint.MaxValue || !TryReadHintName(image, (uint)hintNameRva, dllName, tableKind, warnings, out var fnName))
                    {
                        continue;
                    }

                    functions.Add(fnName);
                }
            }
            else
            {
                var raw = BinaryPrimitives.ReadUInt32LittleEndian(entrySlice);
                if (raw == 0)
                {
                    break;
                }

                if ((raw & 0x8000_0000u) != 0)
                {
                    functions.Add($"Ordinal#{raw & 0xFFFFu}");
                }
                else
                {
                    var hintNameRva = raw & 0x7FFF_FFFFu;
                    if (!TryReadHintName(image, hintNameRva, dllName, tableKind, warnings, out var fnName))
                    {
                        continue;
                    }

                    functions.Add(fnName);
                }
            }

            if (i == MaxFunctionsPerModule - 1)
            {
                warnings.Add($"Imported function list for '{dllName}' ({tableKind}) capped at {MaxFunctionsPerModule} entries.");
            }
        }

        result = functions;
        return true;
    }

    private static bool TryReadHintName(
        PeImageAccessor image,
        uint hintNameRva,
        string dllName,
        string tableKind,
        List<string> warnings,
        out string functionName)
    {
        functionName = string.Empty;
        if (hintNameRva > uint.MaxValue - 2)
        {
            warnings.Add($"Hint/Name RVA 0x{hintNameRva:X} for '{dllName}' ({tableKind}) overflowed.");
            return false;
        }

        // Skip 2-byte hint ordinal before null-terminated ASCII function name.
        if (!image.TryReadNullTerminatedAscii(hintNameRva + 2, out var name, out _) || string.IsNullOrEmpty(name))
        {
            warnings.Add($"Hint/Name entry at RVA 0x{hintNameRva:X} for '{dllName}' ({tableKind}) could not be read.");
            return false;
        }

        functionName = name;
        return true;
    }

    private static bool TryResolveModule(
        string dllName,
        PeDependencyKind kind,
        PeArchitecture rootArch,
        IReadOnlyList<string> searchDirs,
        IReadOnlyList<string> functions,
        List<string> warnings,
        CancellationToken cancel,
        out PeImportedModule module)
    {
        var trimmed = dllName.Trim();

        if (IsApiSetDll(trimmed))
        {
            module = new PeImportedModule(trimmed, kind, PeDependencyStatus.VirtualApiSet, null, null, null, functions);
            return true;
        }

        if (KnownDlls.Contains(trimmed))
        {
            module = new PeImportedModule(trimmed, kind, PeDependencyStatus.KnownDll, null, null, null, functions);
            return true;
        }

        if (!IsSafeModuleFileName(trimmed))
        {
            warnings.Add($"Skipped filesystem lookup for suspicious module name '{trimmed}'.");
            module = new PeImportedModule(
                trimmed,
                kind,
                PeDependencyStatus.Unknown,
                null,
                null,
                RuntimeDependencyCatalog.FindHintId(trimmed, rootArch),
                functions);
            return true;
        }

        foreach (var dir in searchDirs)
        {
            if (cancel.IsCancellationRequested)
            {
                module = default!;
                return false;
            }

            if (!TryResolveCandidatePath(dir, trimmed, out var candidatePath))
            {
                continue;
            }

            if (!File.Exists(candidatePath))
            {
                continue;
            }

            var resolvedArch = TryReadPeArchitecture(candidatePath);
            var isMismatch = IsBitnessMismatch(rootArch, resolvedArch);
            var status = isMismatch ? PeDependencyStatus.BitnessMismatch : PeDependencyStatus.Resolved;
            var hintId = isMismatch ? RuntimeDependencyCatalog.FindHintId(trimmed, rootArch) : null;

            module = new PeImportedModule(trimmed, kind, status, candidatePath, resolvedArch, hintId, functions);
            return true;
        }

        module = new PeImportedModule(
            trimmed,
            kind,
            PeDependencyStatus.Missing,
            null,
            null,
            RuntimeDependencyCatalog.FindHintId(trimmed, rootArch),
            functions);
        return true;
    }

    private static bool IsBitnessMismatch(PeArchitecture rootArch, PeArchitecture? resolvedArch)
    {
        if (resolvedArch is null or PeArchitecture.Unknown or PeArchitecture.AnyCpu)
        {
            return false;
        }

        if (rootArch is PeArchitecture.Unknown or PeArchitecture.AnyCpu)
        {
            return false;
        }

        return rootArch != resolvedArch.Value;
    }

    private static bool IsApiSetDll(string name) =>
        name.StartsWith("api-ms-win-", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("ext-ms-win-", StringComparison.OrdinalIgnoreCase);

    private static bool IsSafeModuleFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        if (name.Contains('\\', StringComparison.Ordinal)
            || name.Contains('/', StringComparison.Ordinal)
            || name.Contains(':', StringComparison.Ordinal)
            || name.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        return name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
    }

    private static bool TryResolveCandidatePath(string directory, string moduleName, out string candidatePath)
    {
        candidatePath = string.Empty;
        try
        {
            var fullDir = Path.GetFullPath(directory);
            var combined = Path.GetFullPath(Path.Combine(fullDir, moduleName));
            var prefix = fullDir.EndsWith(Path.DirectorySeparatorChar)
                ? fullDir
                : fullDir + Path.DirectorySeparatorChar;

            if (!combined.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            candidatePath = combined;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static PeArchitecture? TryReadPeArchitecture(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new PEReader(stream, PEStreamOptions.Default);
            var headers = reader.PEHeaders;
            if (headers.PEHeader is null)
            {
                return PeArchitecture.Unknown;
            }

            CorHeader? corHeader = null;
            if (headers.PEHeader.CorHeaderTableDirectory.Size > 0)
            {
                try
                {
                    corHeader = headers.CorHeader;
                }
                catch (Exception ex) when (ex is BadImageFormatException or InvalidOperationException)
                {
                }
            }

            return MapArchitecture(headers.CoffHeader.Machine, corHeader);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException or ArgumentException)
        {
            return PeArchitecture.Unknown;
        }
    }

    private static PeArchitecture MapArchitecture(Machine machine, CorHeader? corHeader)
    {
        if (machine == Machine.I386
            && corHeader is not null
            && (corHeader.Flags & CorFlags.ILOnly) != 0
            && (corHeader.Flags & CorFlags.Requires32Bit) == 0)
        {
            return PeArchitecture.AnyCpu;
        }

        return machine switch
        {
            Machine.I386 => PeArchitecture.X86,
            Machine.Amd64 => PeArchitecture.X64,
            Machine.Arm64 => PeArchitecture.Arm64,
            Machine.Arm or Machine.ArmThumb2 or Machine.Thumb => PeArchitecture.Arm,
            _ => PeArchitecture.Unknown,
        };
    }

    private static IReadOnlyList<string> BuildSearchDirectories(string? ownerDirectory, IReadOnlyList<string>? additionalSearchDirectories)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir))
            {
                return;
            }

            try
            {
                var full = Path.GetFullPath(dir);
                if (seen.Add(full) && Directory.Exists(full))
                {
                    result.Add(full);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException or UnauthorizedAccessException)
            {
            }
        }

        TryAdd(ownerDirectory);
        if (additionalSearchDirectories is not null)
        {
            foreach (var dir in additionalSearchDirectories)
            {
                TryAdd(dir);
            }
        }

        return result;
    }

    private static PeDependencyReport InvalidReport(string label, string error) =>
        new(
            FilePath: label,
            IsValidPe: false,
            Architecture: PeArchitecture.Unknown,
            IsPe64: false,
            IsDotNetManaged: false,
            Dependencies: Array.Empty<PeImportedModule>(),
            Warnings: Array.Empty<string>(),
            Error: error);

    private sealed class PeImageAccessor
    {
        private readonly byte[]? _bytes;
        private readonly Stream? _stream;
        private readonly long _imageLength;
        private readonly PEHeaders _headers;
        private readonly byte[]? _scratch;

        private PeImageAccessor(byte[]? bytes, Stream? stream, long imageLength, PEHeaders headers)
        {
            _bytes = bytes;
            _stream = stream;
            _imageLength = imageLength;
            _headers = headers;
            _scratch = stream is not null ? new byte[MaxAsciiStringLength] : null;
        }

        public static PeImageAccessor FromBytes(byte[] bytes, PEHeaders headers) =>
            new(bytes, stream: null, bytes.Length, headers);

        public static PeImageAccessor FromStream(Stream stream, long imageLength, PEHeaders headers) =>
            new(bytes: null, stream, imageLength, headers);

        public bool TryReadBytes(uint rva, Span<byte> destination)
        {
            if (!TryMapRvaToFileOffset(rva, out var fileOffset, out var available))
            {
                return false;
            }

            if (destination.Length > available)
            {
                return false;
            }

            if (_bytes is not null)
            {
                _bytes.AsSpan((int)fileOffset, destination.Length).CopyTo(destination);
                return true;
            }

            return ReadExactFromStream(fileOffset, destination) == destination.Length;
        }

        public bool TryReadNullTerminatedAscii(uint rva, out string value, out bool truncated)
        {
            value = string.Empty;
            truncated = false;
            if (!TryMapRvaToFileOffset(rva, out var fileOffset, out var available) || available <= 0)
            {
                return false;
            }

            var scanLimit = (int)Math.Min(available, MaxAsciiStringLength);
            ReadOnlySpan<byte> span;
            if (_bytes is not null)
            {
                span = _bytes.AsSpan((int)fileOffset, scanLimit);
            }
            else
            {
                var buffer = _scratch!.AsSpan(0, scanLimit);
                var read = ReadExactFromStream(fileOffset, buffer);
                if (read <= 0)
                {
                    return false;
                }

                span = buffer.Slice(0, read);
            }

            var nullIndex = span.IndexOf((byte)0);
            if (nullIndex >= 0)
            {
                if (nullIndex == 0)
                {
                    return false;
                }

                value = Encoding.ASCII.GetString(span.Slice(0, nullIndex));
                return true;
            }

            if (span.Length == MaxAsciiStringLength)
            {
                truncated = true;
                value = Encoding.ASCII.GetString(span);
                return true;
            }

            // Reached end of section/file without a NUL terminator.
            return false;
        }

        private int ReadExactFromStream(long fileOffset, Span<byte> destination)
        {
            _stream!.Position = fileOffset;
            var totalRead = 0;
            while (totalRead < destination.Length)
            {
                var read = _stream.Read(destination.Slice(totalRead));
                if (read == 0)
                {
                    break;
                }

                totalRead += read;
            }

            return totalRead;
        }

        private bool TryMapRvaToFileOffset(uint rva, out long fileOffset, out long availableBytes)
        {
            fileOffset = 0;
            availableBytes = 0;

            var sectionHeaders = _headers.SectionHeaders;
            for (var i = 0; i < sectionHeaders.Length; i++)
            {
                var section = sectionHeaders[i];
                var virtualAddress = unchecked((uint)section.VirtualAddress);
                var virtualSize = unchecked((uint)section.VirtualSize);
                var rawSize = unchecked((uint)section.SizeOfRawData);
                var rawPointer = section.PointerToRawData;

                var sectionSpan = Math.Max(virtualSize, rawSize);
                if (sectionSpan == 0 || rva < virtualAddress)
                {
                    continue;
                }

                var delta = (ulong)rva - virtualAddress;
                if (delta >= sectionSpan)
                {
                    continue;
                }

                // Virtual-only tail beyond raw file data cannot supply file-backed bytes.
                if (rawPointer < 0 || delta >= rawSize)
                {
                    return false;
                }

                var offsetLong = (long)rawPointer + (long)delta;
                if (offsetLong < 0 || offsetLong >= _imageLength)
                {
                    return false;
                }

                fileOffset = offsetLong;
                var remainingInSection = (long)(rawSize - (uint)delta);
                var remainingInFile = _imageLength - fileOffset;
                availableBytes = Math.Min(remainingInSection, remainingInFile);
                return availableBytes > 0;
            }

            var headerSize = _headers.PEHeader?.SizeOfHeaders ?? 0;
            if (headerSize > 0 && rva < (uint)headerSize && rva < _imageLength)
            {
                fileOffset = rva;
                availableBytes = Math.Min(headerSize, _imageLength) - fileOffset;
                return availableBytes > 0;
            }

            return false;
        }
    }
}
