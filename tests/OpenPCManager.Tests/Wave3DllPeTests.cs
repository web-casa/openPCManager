using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using System.Text;
using OpenPCManager.Core.Diagnostics;
using OpenPCManager.Core.Uninstall;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class Wave3DllPeTests : IDisposable
{
    private readonly DirectoryInfo _tempDir = Directory.CreateTempSubdirectory("openpcmanager-wave3-wx-");

    public void Dispose() => _tempDir.Delete(recursive: true);

    [Fact]
    public void AnalyzeBytes_Pe32Plus_ParsesNormalImportsDelayLoadApiSetAndKnownDlls()
    {
        var peBytes = SyntheticPeBuilder.Build(
            machine: Machine.Amd64,
            isPe64: true,
            normalImports:
            [
                ("KERNEL32.dll", ["CreateFileW", "CloseHandle"]),
                ("api-ms-win-crt-runtime-l1-1-0.dll", ["_initterm"]),
                ("vcruntime140.dll", ["__CxxFrameHandler4"]),
            ],
            delayImports:
            [
                ("ext-ms-win-kernel32-package-l1-1-0.dll", ["GetCurrentPackageFullName"]),
                ("WebView2Loader.dll", ["CreateCoreWebView2EnvironmentWithOptions"]),
            ]);

        var analyzer = new PeDependencyAnalyzer();
        var report = analyzer.AnalyzeBytes(peBytes, "synthetic-x64.exe");

        Assert.True(report.IsValidPe, report.Error);
        Assert.Equal(PeArchitecture.X64, report.Architecture);
        Assert.True(report.IsPe64);
        Assert.False(report.IsDotNetManaged);
        Assert.Empty(report.Warnings);
        Assert.Equal(5, report.Dependencies.Count);

        var kernel = Assert.Single(report.Dependencies, d => d.Name == "KERNEL32.dll");
        Assert.Equal(PeDependencyKind.NormalImport, kernel.Kind);
        Assert.Equal(PeDependencyStatus.KnownDll, kernel.Status);
        Assert.Equal(["CreateFileW", "CloseHandle"], kernel.ImportedFunctions);

        var apiSet = Assert.Single(report.Dependencies, d => d.Name == "api-ms-win-crt-runtime-l1-1-0.dll");
        Assert.Equal(PeDependencyKind.NormalImport, apiSet.Kind);
        Assert.Equal(PeDependencyStatus.VirtualApiSet, apiSet.Status);
        Assert.Equal(["_initterm"], apiSet.ImportedFunctions);

        var vcRuntime = Assert.Single(report.Dependencies, d => d.Name == "vcruntime140.dll");
        Assert.Equal(PeDependencyKind.NormalImport, vcRuntime.Kind);
        Assert.Equal(PeDependencyStatus.Missing, vcRuntime.Status);
        Assert.Equal(RuntimeDependencyCatalog.VcRedist2015To2022X64Id, vcRuntime.RuntimeHintId);
        Assert.Equal(["__CxxFrameHandler4"], vcRuntime.ImportedFunctions);

        var extApiSet = Assert.Single(report.Dependencies, d => d.Name == "ext-ms-win-kernel32-package-l1-1-0.dll");
        Assert.Equal(PeDependencyKind.DelayLoadImport, extApiSet.Kind);
        Assert.Equal(PeDependencyStatus.VirtualApiSet, extApiSet.Status);
        Assert.Equal(["GetCurrentPackageFullName"], extApiSet.ImportedFunctions);

        var webView = Assert.Single(report.Dependencies, d => d.Name == "WebView2Loader.dll");
        Assert.Equal(PeDependencyKind.DelayLoadImport, webView.Kind);
        Assert.Equal(PeDependencyStatus.Missing, webView.Status);
        Assert.Equal(RuntimeDependencyCatalog.EdgeWebView2Id, webView.RuntimeHintId);
        Assert.Equal(["CreateCoreWebView2EnvironmentWithOptions"], webView.ImportedFunctions);
    }

    [Fact]
    public void AnalyzeBytes_Pe32_ParsesNormalDelayLoadAndOrdinalImports()
    {
        var peBytes = SyntheticPeBuilder.Build(
            machine: Machine.I386,
            isPe64: false,
            normalImports:
            [
                ("USER32.dll", ["MessageBoxW", "#42"]),
                ("msvcp120.dll", ["?_Lock@?$basic_streambuf@DU?$char_traits@D@std@@@std@@UAEXXZ"]),
            ],
            delayImports:
            [
                ("d3dx9_43.dll", ["D3DXCreateTextureFromFileW", "#101"]),
            ]);

        var analyzer = new PeDependencyAnalyzer();
        var report = analyzer.AnalyzeBytes(peBytes, "synthetic-x86.exe");

        Assert.True(report.IsValidPe, report.Error);
        Assert.Equal(PeArchitecture.X86, report.Architecture);
        Assert.False(report.IsPe64);
        Assert.False(report.IsDotNetManaged);
        Assert.Empty(report.Warnings);

        var user32 = Assert.Single(report.Dependencies, d => d.Name == "USER32.dll");
        Assert.Equal(PeDependencyStatus.KnownDll, user32.Status);
        Assert.Equal(["MessageBoxW", "Ordinal#42"], user32.ImportedFunctions);

        var msvcp120 = Assert.Single(report.Dependencies, d => d.Name == "msvcp120.dll");
        Assert.Equal(PeDependencyStatus.Missing, msvcp120.Status);
        Assert.Equal(RuntimeDependencyCatalog.VcRedist2013X86Id, msvcp120.RuntimeHintId);

        var d3dx = Assert.Single(report.Dependencies, d => d.Name == "d3dx9_43.dll");
        Assert.Equal(PeDependencyKind.DelayLoadImport, d3dx.Kind);
        Assert.Equal(PeDependencyStatus.Missing, d3dx.Status);
        Assert.Equal(RuntimeDependencyCatalog.DirectXJune2010Id, d3dx.RuntimeHintId);
        Assert.Equal(["D3DXCreateTextureFromFileW", "Ordinal#101"], d3dx.ImportedFunctions);
    }

    [Fact]
    public void AnalyzeBytes_Pe32Plus_OrdinalImportParsed()
    {
        var peBytes = SyntheticPeBuilder.Build(
            machine: Machine.Amd64,
            isPe64: true,
            normalImports: [("ws2_32.dll", ["#115", "WSAStartup"])]);

        var report = new PeDependencyAnalyzer().AnalyzeBytes(peBytes, "ordinal-x64.exe");

        Assert.True(report.IsValidPe, report.Error);
        var ws2 = Assert.Single(report.Dependencies);
        Assert.Equal(PeDependencyStatus.KnownDll, ws2.Status);
        Assert.Equal(["Ordinal#115", "WSAStartup"], ws2.ImportedFunctions);
    }

    [Theory]
    [InlineData(Machine.Amd64, true, PeArchitecture.X64, Machine.I386, false, PeArchitecture.X86)]
    [InlineData(Machine.I386, false, PeArchitecture.X86, Machine.Amd64, true, PeArchitecture.X64)]
    [InlineData(Machine.Arm64, true, PeArchitecture.Arm64, Machine.Amd64, true, PeArchitecture.X64)]
    public void Analyze_Detects0xC000007BBitnessMismatch(
        Machine rootMachine,
        bool rootIsPe64,
        PeArchitecture expectedRootArch,
        Machine depMachine,
        bool depIsPe64,
        PeArchitecture expectedDepArch)
    {
        var caseDir = Path.Combine(_tempDir.FullName, $"{expectedRootArch}-vs-{expectedDepArch}");
        Directory.CreateDirectory(caseDir);

        var depPath = Path.Combine(caseDir, "vcruntime140.dll");
        File.WriteAllBytes(depPath, SyntheticPeBuilder.Build(depMachine, depIsPe64));

        var appPath = Path.Combine(caseDir, "app.exe");
        File.WriteAllBytes(appPath, SyntheticPeBuilder.Build(
            rootMachine,
            rootIsPe64,
            normalImports: [("vcruntime140.dll", ["memcpy"])]));

        var report = new PeDependencyAnalyzer().Analyze(appPath);

        Assert.True(report.IsValidPe, report.Error);
        Assert.Equal(expectedRootArch, report.Architecture);
        var dep = Assert.Single(report.Dependencies);
        Assert.Equal(PeDependencyStatus.BitnessMismatch, dep.Status);
        Assert.Equal(expectedDepArch, dep.ResolvedArch);
        Assert.Equal(depPath, dep.ResolvedPath);
        Assert.NotNull(dep.RuntimeHintId);
    }

    [Fact]
    public void Analyze_ResolvesMatchingArchitectureFromAdditionalSearchDirectory()
    {
        var appDir = Path.Combine(_tempDir.FullName, "app");
        var sysDir = Path.Combine(_tempDir.FullName, "sys");
        Directory.CreateDirectory(appDir);
        Directory.CreateDirectory(sysDir);

        var helperPath = Path.Combine(sysDir, "customhelper.dll");
        File.WriteAllBytes(helperPath, SyntheticPeBuilder.Build(Machine.Amd64, isPe64: true));

        var appPath = Path.Combine(appDir, "host.exe");
        File.WriteAllBytes(appPath, SyntheticPeBuilder.Build(
            Machine.Amd64,
            isPe64: true,
            normalImports: [("customhelper.dll", ["RunHelper"])]));

        var analyzer = new PeDependencyAnalyzer();

        var missingReport = analyzer.Analyze(appPath);
        Assert.Equal(PeDependencyStatus.Missing, Assert.Single(missingReport.Dependencies).Status);

        var resolvedReport = analyzer.Analyze(appPath, [sysDir]);
        var dep = Assert.Single(resolvedReport.Dependencies);
        Assert.Equal(PeDependencyStatus.Resolved, dep.Status);
        Assert.Equal(PeArchitecture.X64, dep.ResolvedArch);
        Assert.Equal(helperPath, dep.ResolvedPath);
        Assert.Null(dep.RuntimeHintId);
    }

    [Fact]
    public void AnalyzeBytes_DetectsDotNetCorHeaderAndAnyCpuVsRequires32Bit()
    {
        var anyCpuBytes = SyntheticPeBuilder.Build(
            Machine.I386,
            isPe64: false,
            includeCorHeader: true,
            corFlags: CorFlags.ILOnly);

        var x86ManagedBytes = SyntheticPeBuilder.Build(
            Machine.I386,
            isPe64: false,
            includeCorHeader: true,
            corFlags: CorFlags.ILOnly | CorFlags.Requires32Bit);

        var analyzer = new PeDependencyAnalyzer();

        var anyCpuReport = analyzer.AnalyzeBytes(anyCpuBytes, "anycpu.dll");
        Assert.True(anyCpuReport.IsValidPe, anyCpuReport.Error);
        Assert.True(anyCpuReport.IsDotNetManaged);
        Assert.Equal(PeArchitecture.AnyCpu, anyCpuReport.Architecture);

        var x86Report = analyzer.AnalyzeBytes(x86ManagedBytes, "x86-managed.exe");
        Assert.True(x86Report.IsValidPe, x86Report.Error);
        Assert.True(x86Report.IsDotNetManaged);
        Assert.Equal(PeArchitecture.X86, x86Report.Architecture);
    }

    [Fact]
    public void AnalyzeBytes_MalformedInputsNeverCrashOrLoop()
    {
        var analyzer = new PeDependencyAnalyzer();

        // Empty buffer
        Assert.False(analyzer.AnalyzeBytes([], "empty.bin").IsValidPe);

        // Truncated DOS header
        Assert.False(analyzer.AnalyzeBytes([0x4D, 0x5A, 0x90], "tiny.exe").IsValidPe);

        // Garbage bytes
        var garbage = new byte[256];
        for (var i = 0; i < garbage.Length; i++)
        {
            garbage[i] = (byte)(i * 37);
        }

        Assert.False(analyzer.AnalyzeBytes(garbage, "garbage.bin").IsValidPe);

        // Out-of-bounds ImportTableDirectory RVA on an otherwise valid PE
        var badImportRva = SyntheticPeBuilder.Build(Machine.Amd64, isPe64: true, corruptImportRva: 0x00FF_0000);
        var badRvaReport = analyzer.AnalyzeBytes(badImportRva, "bad-import-rva.exe");
        Assert.True(badRvaReport.IsValidPe);
        Assert.Empty(badRvaReport.Dependencies);
        Assert.NotEmpty(badRvaReport.Warnings);

        // Suspicious traversal DLL name must not escape search dir
        var traversalPe = SyntheticPeBuilder.Build(
            Machine.Amd64,
            isPe64: true,
            normalImports: [( @"..\secret.dll", ["Leak"] )]);
        var traversalReport = analyzer.AnalyzeBytes(traversalPe, "traversal.exe", [_tempDir.FullName]);
        Assert.True(traversalReport.IsValidPe);
        Assert.Equal(PeDependencyStatus.Unknown, Assert.Single(traversalReport.Dependencies).Status);
        Assert.NotEmpty(traversalReport.Warnings);

        // Unterminated ASCII name in import table
        var unterminatedPe = SyntheticPeBuilder.Build(
            Machine.Amd64,
            isPe64: true,
            normalImports: [("broken.dll", ["Fn"])],
            corruptNullTerminators: true);
        var unterminatedReport = analyzer.AnalyzeBytes(unterminatedPe, "unterminated.exe");
        Assert.True(unterminatedReport.IsValidPe);
        Assert.NotEmpty(unterminatedReport.Warnings);

        // Non-existent file
        Assert.False(analyzer.Analyze(Path.Combine(_tempDir.FullName, "does-not-exist.exe")).IsValidPe);
    }

    [Theory]
    [InlineData("vcruntime140.dll", PeArchitecture.X64, "Microsoft.VCRedist.2015+.x64")]
    [InlineData("vcruntime140_1.dll", PeArchitecture.X64, "Microsoft.VCRedist.2015+.x64")]
    [InlineData("msvcp140.dll", PeArchitecture.X86, "Microsoft.VCRedist.2015+.x86")]
    [InlineData("concrt140.dll", PeArchitecture.Arm64, "Microsoft.VCRedist.2015+.arm64")]
    [InlineData("vccorlib140.dll", PeArchitecture.X64, "Microsoft.VCRedist.2015+.x64")]
    [InlineData("msvcr120.dll", PeArchitecture.X64, "Microsoft.VCRedist.2013.x64")]
    [InlineData("msvcp120.dll", PeArchitecture.X86, "Microsoft.VCRedist.2013.x86")]
    [InlineData("vcomp120.dll", PeArchitecture.X64, "Microsoft.VCRedist.2013.x64")]
    [InlineData("msvcr100.dll", PeArchitecture.X64, "Microsoft.VCRedist.2010.x64")]
    [InlineData("msvcp100.dll", PeArchitecture.X86, "Microsoft.VCRedist.2010.x86")]
    [InlineData("d3dx9_43.dll", PeArchitecture.X64, "Microsoft.DirectX")]
    [InlineData("xinput1_3.dll", PeArchitecture.X86, "Microsoft.DirectX")]
    [InlineData("xaudio2_7.dll", PeArchitecture.X64, "Microsoft.DirectX")]
    [InlineData("d3dcompiler_43.dll", PeArchitecture.X64, "Microsoft.DirectX")]
    [InlineData("WebView2Loader.dll", PeArchitecture.X64, "Microsoft.EdgeWebView2Runtime")]
    [InlineData("hostfxr.dll", PeArchitecture.X64, "Microsoft.DotNet.DesktopRuntime.8")]
    [InlineData("hostpolicy.dll", PeArchitecture.X86, "Microsoft.DotNet.DesktopRuntime.8")]
    [InlineData("coreclr.dll", PeArchitecture.Arm64, "Microsoft.DotNet.DesktopRuntime.8")]
    public void RuntimeDependencyCatalog_MapsKnownRuntimesToOfficialMicrosoftWingetIds(
        string dllName,
        PeArchitecture arch,
        string expectedWingetId)
    {
        var rec = RuntimeDependencyCatalog.Resolve(dllName, arch);
        Assert.False(rec.IsPrivateAppDll);
        Assert.Equal(expectedWingetId, rec.WingetPackageId);
        Assert.NotNull(rec.OfficialDownloadUrl);
        AssertOfficialMicrosoftHttpsUrl(rec.OfficialDownloadUrl);
    }

    [Fact]
    public void RuntimeDependencyCatalog_AllKnownUrlsAreStrictlyOfficialMicrosoftHttps()
    {
        var all = RuntimeDependencyCatalog.GetAllKnownRuntimes();
        Assert.NotEmpty(all);

        foreach (var item in all)
        {
            Assert.False(item.IsPrivateAppDll);
            Assert.NotNull(item.OfficialDownloadUrl);
            AssertOfficialMicrosoftHttpsUrl(item.OfficialDownloadUrl);
            Assert.False(item.OfficialDownloadUrl.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Theory]
    [InlineData("mygame_plugin.dll")]
    [InlineData("proprietary_codec.dll")]
    [InlineData("unknown_vendor.dll")]
    public void RuntimeDependencyCatalog_UnknownDllIsClassifiedAsPrivateAppDll(string dllName)
    {
        var rec = RuntimeDependencyCatalog.Resolve(dllName, PeArchitecture.X64);
        Assert.True(rec.IsPrivateAppDll);
        Assert.Null(rec.WingetPackageId);
        Assert.Null(rec.OfficialDownloadUrl);
        Assert.Contains("reinstall", rec.Guidance, StringComparison.OrdinalIgnoreCase);
        Assert.Null(RuntimeDependencyCatalog.FindHintId(dllName));
    }

    [Fact]
    public void PeSignatureInspector_HandlesMissingExistingAndCancelledFiles()
    {
        var missingPath = Path.Combine(_tempDir.FullName, "missing.dll");
        var inspector = new PeSignatureInspector(_ => AuthenticodeStatus.ValidMicrosoft);

        var missing = inspector.Inspect(missingPath, TestContext.Current.CancellationToken);
        Assert.False(missing.Exists);
        Assert.Equal(AuthenticodeStatus.Unavailable, missing.AuthenticodeStatus);
        Assert.False(missing.IsMicrosoftSigned);

        var realPePath = typeof(PeDependencyAnalyzer).Assembly.Location;
        var existing = inspector.Inspect(realPePath, TestContext.Current.CancellationToken);
        Assert.True(existing.Exists);
        Assert.Equal(AuthenticodeStatus.ValidMicrosoft, existing.AuthenticodeStatus);
        Assert.True(existing.IsMicrosoftSigned);
        Assert.Equal("WebCasa", existing.CompanyName);
        Assert.Equal("openPCManager", existing.ProductName);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelled = inspector.Inspect(realPePath, cts.Token);
        Assert.False(cancelled.Exists);
        Assert.Equal(AuthenticodeStatus.Unavailable, cancelled.AuthenticodeStatus);
    }

    private static void AssertOfficialMicrosoftHttpsUrl(string url)
    {
        Assert.True(Uri.TryCreate(url, UriKind.Absolute, out var uri), $"Invalid URL: {url}");
        Assert.Equal(Uri.UriSchemeHttps, uri.Scheme);
        Assert.True(
            uri.Host.Equals("microsoft.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".microsoft.com", StringComparison.OrdinalIgnoreCase),
            $"URL must be on an official Microsoft domain, got: {url}");
    }

    /// <summary>
    /// Minimal pure-managed synthetic PE32/PE32+ builder for unit tests.
    /// Places headers at 0x000..0x1FF and a single <c>.rdata</c> section at RVA 0x1000 / file offset 0x200.
    /// </summary>
    private static class SyntheticPeBuilder
    {
        private const int SectionFileOffset = 0x200;
        private const int SectionRva = 0x1000;
        private const int SectionSize = 0x2000;
        private const int TotalSize = SectionFileOffset + SectionSize;

        public static byte[] Build(
            Machine machine,
            bool isPe64,
            IReadOnlyList<(string DllName, string[] Functions)>? normalImports = null,
            IReadOnlyList<(string DllName, string[] Functions)>? delayImports = null,
            bool includeCorHeader = false,
            CorFlags corFlags = CorFlags.ILOnly,
            int? corruptImportRva = null,
            bool corruptNullTerminators = false)
        {
            var buf = new byte[TotalSize];
            var span = buf.AsSpan();

            // DOS Header
            span[0] = (byte)'M';
            span[1] = (byte)'Z';
            const int peOffset = 0x80;
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(0x3C, 4), peOffset);

            // PE Signature
            span[peOffset] = (byte)'P';
            span[peOffset + 1] = (byte)'E';

            // COFF File Header (20 bytes at peOffset + 4)
            var coff = peOffset + 4;
            BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(coff + 0, 2), (ushort)machine);
            BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(coff + 2, 2), 1); // NumberOfSections
            var optionalHeaderSize = isPe64 ? 240 : 224;
            BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(coff + 16, 2), (ushort)optionalHeaderSize);
            BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(coff + 18, 2), 0x0102); // EXECUTABLE_IMAGE | 32BIT_MACHINE

            // Optional Header
            var opt = coff + 20;
            BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(opt, 2), isPe64 ? (ushort)0x20B : (ushort)0x10B);
            if (isPe64)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(opt + 24, 8), 0x0000_0001_4000_0000ul); // ImageBase
                BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(opt + 32, 4), 0x1000); // SectionAlignment
                BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(opt + 36, 4), 0x200); // FileAlignment
                BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(opt + 56, 4), 0x3000); // SizeOfImage
                BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(opt + 60, 4), SectionFileOffset); // SizeOfHeaders
                BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(opt + 108, 4), 16); // NumberOfRvaAndSizes
            }
            else
            {
                BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(opt + 28, 4), 0x0040_0000u); // ImageBase
                BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(opt + 32, 4), 0x1000); // SectionAlignment
                BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(opt + 36, 4), 0x200); // FileAlignment
                BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(opt + 56, 4), 0x3000); // SizeOfImage
                BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(opt + 60, 4), SectionFileOffset); // SizeOfHeaders
                BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(opt + 92, 4), 16); // NumberOfRvaAndSizes
            }

            var dataDirOffset = opt + (isPe64 ? 112 : 96);

            // Section Header (.rdata, 40 bytes)
            var sec = opt + optionalHeaderSize;
            Encoding.ASCII.GetBytes(".rdata").CopyTo(span.Slice(sec, 8));
            BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(sec + 8, 4), SectionSize); // VirtualSize
            BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(sec + 12, 4), SectionRva); // VirtualAddress
            BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(sec + 16, 4), SectionSize); // SizeOfRawData
            BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(sec + 20, 4), SectionFileOffset); // PointerToRawData
            BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(sec + 36, 4), 0x4000_0040); // CNT_INITIALIZED_DATA | MEM_READ

            var cursor = SectionFileOffset;
            int ToRva(int fileOffset) => SectionRva + (fileOffset - SectionFileOffset);
            int Align(int value, int alignment) => (value + alignment - 1) & ~(alignment - 1);

            int WriteAscii(string text)
            {
                var start = cursor;
                var bytes = Encoding.ASCII.GetBytes(text);
                bytes.CopyTo(buf.AsSpan(cursor, bytes.Length));
                cursor += bytes.Length + 1; // NUL terminator
                return ToRva(start);
            }

            int WriteThunkTable(string[] functions)
            {
                cursor = Align(cursor, 8);
                var tableStart = cursor;
                var entrySize = isPe64 ? 8 : 4;
                cursor += (functions.Length + 1) * entrySize; // reserve space + zero terminator

                for (var i = 0; i < functions.Length; i++)
                {
                    var fn = functions[i];
                    var slot = tableStart + i * entrySize;
                    if (fn.StartsWith('#') && ushort.TryParse(fn.AsSpan(1), out var ordinal))
                    {
                        if (isPe64)
                        {
                            BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(slot, 8), 0x8000_0000_0000_0000ul | ordinal);
                        }
                        else
                        {
                            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(slot, 4), 0x8000_0000u | ordinal);
                        }
                    }
                    else
                    {
                        var hintStart = cursor;
                        cursor += 2; // Hint uint16 = 0
                        _ = WriteAscii(fn);
                        var hintRva = (uint)ToRva(hintStart);
                        if (isPe64)
                        {
                            BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(slot, 8), hintRva);
                        }
                        else
                        {
                            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(slot, 4), hintRva);
                        }
                    }
                }

                return ToRva(tableStart);
            }

            if (normalImports is { Count: > 0 })
            {
                cursor = Align(cursor, 8);
                var descTableStart = cursor;
                var descTableSize = (normalImports.Count + 1) * 20;
                cursor += descTableSize;

                for (var i = 0; i < normalImports.Count; i++)
                {
                    var (dllName, funcs) = normalImports[i];
                    var nameRva = WriteAscii(dllName);
                    var iltRva = WriteThunkTable(funcs);

                    var descOffset = descTableStart + i * 20;
                    BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(descOffset + 0, 4), (uint)iltRva); // OriginalFirstThunk
                    BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(descOffset + 12, 4), (uint)nameRva); // Name
                    BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(descOffset + 16, 4), (uint)iltRva); // FirstThunk
                }

                // Import Table is Data Directory index 1
                var dir1 = dataDirOffset + 1 * 8;
                BinaryPrimitives.WriteInt32LittleEndian(span.Slice(dir1, 4), corruptImportRva ?? ToRva(descTableStart));
                BinaryPrimitives.WriteInt32LittleEndian(span.Slice(dir1 + 4, 4), descTableSize);
            }
            else if (corruptImportRva.HasValue)
            {
                var dir1 = dataDirOffset + 1 * 8;
                BinaryPrimitives.WriteInt32LittleEndian(span.Slice(dir1, 4), corruptImportRva.Value);
                BinaryPrimitives.WriteInt32LittleEndian(span.Slice(dir1 + 4, 4), 20);
            }

            if (delayImports is { Count: > 0 })
            {
                cursor = Align(cursor, 8);
                var delayTableStart = cursor;
                var delayTableSize = (delayImports.Count + 1) * 32;
                cursor += delayTableSize;

                for (var i = 0; i < delayImports.Count; i++)
                {
                    var (dllName, funcs) = delayImports[i];
                    var nameRva = WriteAscii(dllName);
                    var intRva = WriteThunkTable(funcs);

                    var descOffset = delayTableStart + i * 32;
                    BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(descOffset + 0, 4), 1); // grAttrs = dlattrRva
                    BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(descOffset + 4, 4), (uint)nameRva); // rvaDLLName
                    BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(descOffset + 16, 4), (uint)intRva); // rvaINT
                }

                // Delay-Load Import Table is Data Directory index 13
                var dir13 = dataDirOffset + 13 * 8;
                BinaryPrimitives.WriteInt32LittleEndian(span.Slice(dir13, 4), ToRva(delayTableStart));
                BinaryPrimitives.WriteInt32LittleEndian(span.Slice(dir13 + 4, 4), delayTableSize);
            }

            if (includeCorHeader)
            {
                cursor = Align(cursor, 8);
                var metadataOffset = cursor;
                const int metadataSize = 32;
                BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(metadataOffset + 0, 4), 0x424A5342); // "BSJB"
                BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(metadataOffset + 4, 2), 1); // MajorVersion
                BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(metadataOffset + 6, 2), 1); // MinorVersion
                BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(metadataOffset + 12, 4), 12); // VersionLength
                Encoding.ASCII.GetBytes("v4.0.30319").CopyTo(span.Slice(metadataOffset + 16, 10));
                cursor += metadataSize;

                cursor = Align(cursor, 8);
                var corOffset = cursor;
                const int corSize = 72;
                cursor += corSize;

                BinaryPrimitives.WriteInt32LittleEndian(span.Slice(corOffset + 0, 4), corSize); // cb
                BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(corOffset + 4, 2), 2); // MajorRuntimeVersion
                BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(corOffset + 6, 2), 5); // MinorRuntimeVersion
                BinaryPrimitives.WriteInt32LittleEndian(span.Slice(corOffset + 8, 4), ToRva(metadataOffset)); // MetaData.RVA
                BinaryPrimitives.WriteInt32LittleEndian(span.Slice(corOffset + 12, 4), metadataSize); // MetaData.Size
                BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(corOffset + 16, 4), (uint)corFlags);

                // CLR Runtime Header is Data Directory index 14
                var dir14 = dataDirOffset + 14 * 8;
                BinaryPrimitives.WriteInt32LittleEndian(span.Slice(dir14, 4), ToRva(corOffset));
                BinaryPrimitives.WriteInt32LittleEndian(span.Slice(dir14 + 4, 4), corSize);
            }

            if (corruptNullTerminators)
            {
                // Replace all zero bytes after the first import name with 'A' to simulate an unterminated string running to EOF.
                for (var i = SectionFileOffset + 40; i < buf.Length; i++)
                {
                    if (buf[i] == 0)
                    {
                        buf[i] = (byte)'A';
                    }
                }
            }

            return buf;
        }
    }
}
