using System.Diagnostics;
using System.Runtime.InteropServices;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.SystemClean;

namespace OpenPCManager.Windows;

/// <summary>
/// Strictly read-only estimator for <c>Windows.old</c>, per-drive Recycle Bins
/// (<c>SHQueryRecycleBinW</c>), and third-party driver store packages (<c>pnputil.exe /enum-drivers</c>).
/// </summary>
public sealed class ExtendedSystemEstimator(
    IFileReader? fileReader = null,
    TimeProvider? clock = null) : IExtendedSystemEstimator
{
    private readonly IFileReader _reader = fileReader ?? new FileReader();
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Func<CancellationToken, Task<(int ExitCode, string StdOut, string StdErr)>> _pnputilRunner = RunPnputilDefaultAsync;

    internal ExtendedSystemEstimator(
        IFileReader? fileReader,
        TimeProvider? clock,
        Func<CancellationToken, Task<(int ExitCode, string StdOut, string StdErr)>> pnputilRunner)
        : this(fileReader, clock)
    {
        _pnputilRunner = pnputilRunner;
    }

    // Targets 64-bit Windows (win-x64 / win-arm64) where SHQUERYRBINFO uses natural 8-byte alignment (24 bytes).
    [StructLayout(LayoutKind.Sequential)]
    private struct ShQueryRbInfo
    {
        public uint Size;
        public long SizeBytes;
        public long NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBinW(string? rootPath, ref ShQueryRbInfo queryRbInfo);

    public WindowsOldEstimate EstimateWindowsOld(
        string? windowsOldPath = null,
        int maxEntries = 50_000,
        int maxDepth = 16,
        CancellationToken cancel = default)
    {
        if (maxEntries <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxEntries));
        }

        if (maxDepth < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxDepth));
        }

        var target = string.IsNullOrWhiteSpace(windowsOldPath)
            ? DefaultWindowsOldPath()
            : windowsOldPath;

        cancel.ThrowIfCancellationRequested();

        RootState state;
        try
        {
            state = _reader.Probe(target);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new WindowsOldEstimate(false, target, 0, 0, false, 1);
        }

        if (state != RootState.Directory)
        {
            return new WindowsOldEstimate(false, target, 0, 0, false, state == RootState.Missing ? 0 : 1);
        }

        DateTimeOffset? lastWrite = null;
        try
        {
            lastWrite = new DateTimeOffset(Directory.GetLastWriteTimeUtc(target), TimeSpan.Zero);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        long totalBytes = 0;
        var totalFiles = 0;
        var skipped = 0;
        var seenEntries = 0;
        var truncated = false;

        var stack = new Stack<(string Dir, int Depth)>();
        stack.Push((target, 0));

        while (stack.Count > 0)
        {
            cancel.ThrowIfCancellationRequested();

            var (dir, depth) = stack.Pop();
            IReadOnlyList<DirectoryEntry> entries;
            try
            {
                entries = _reader.List(dir);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                skipped++;
                continue;
            }

            foreach (var entry in entries)
            {
                cancel.ThrowIfCancellationRequested();

                if (seenEntries >= maxEntries)
                {
                    truncated = true;
                    break;
                }

                seenEntries++;

                if (entry.Kind is EntryKind.ReparsePoint or EntryKind.CloudOnly)
                {
                    skipped++;
                    continue;
                }

                var entryPath = Path.Combine(dir, entry.Name);
                if (entry.Kind == EntryKind.Directory)
                {
                    if (depth < maxDepth)
                    {
                        stack.Push((entryPath, depth + 1));
                    }
                    else
                    {
                        truncated = true;
                        skipped++;
                    }
                }
                else if (entry.Kind == EntryKind.File)
                {
                    try
                    {
                        totalBytes += Math.Max(0, _reader.Identify(entryPath).Bytes);
                        totalFiles++;
                    }
                    catch (Exception e) when (e is LinkedPathException or IOException or UnauthorizedAccessException)
                    {
                        skipped++;
                    }
                }
            }

            if (seenEntries >= maxEntries)
            {
                truncated = true;
                break;
            }
        }

        return new WindowsOldEstimate(true, target, totalBytes, totalFiles, truncated, skipped, lastWrite);
    }

    public IReadOnlyList<RecycleBinEstimate> EstimateRecycleBins(CancellationToken cancel = default)
    {
        var results = new List<RecycleBinEstimate>();
        DriveInfo[] drives;
        try
        {
            drives = DriveInfo.GetDrives();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return results;
        }

        foreach (var drive in drives)
        {
            cancel.ThrowIfCancellationRequested();

            bool isFixedReady;
            try
            {
                isFixedReady = drive.DriveType == DriveType.Fixed && drive.IsReady;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            if (!isFixedReady)
            {
                continue;
            }

            var info = new ShQueryRbInfo { Size = (uint)Marshal.SizeOf<ShQueryRbInfo>() };
            var hr = SHQueryRecycleBinW(drive.Name, ref info);
            if (hr == 0)
            {
                results.Add(new RecycleBinEstimate(
                    drive.Name,
                    Math.Max(0, info.SizeBytes),
                    Math.Max(0, info.NumItems),
                    Available: true));
            }
            else
            {
                results.Add(new RecycleBinEstimate(
                    drive.Name,
                    SizeBytes: 0,
                    ItemCount: 0,
                    Available: false,
                    Error: $"HRESULT 0x{hr:X8}"));
            }
        }

        return results;
    }

    public async Task<DriverStoreEstimate> EnumerateDriverStoreAsync(CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        try
        {
            var (exitCode, stdOut, stdErr) = await _pnputilRunner(cancel).ConfigureAwait(false);
            if (exitCode != 0)
            {
                var detail = string.IsNullOrWhiteSpace(stdErr) ? $"pnputil exited with code {exitCode}." : stdErr.Trim();
                return new DriverStoreEstimate([], Succeeded: false, Error: detail);
            }

            var packages = ParsePnputilEnumDrivers(stdOut);
            return new DriverStoreEstimate(packages, Succeeded: true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return new DriverStoreEstimate([], Succeeded: false, Error: e.Message);
        }
    }

    public async Task<ExtendedSystemEstimate> ReadEstimateAsync(CancellationToken cancel = default)
    {
        var windowsOld = EstimateWindowsOld(cancel: cancel);
        var recycleBins = EstimateRecycleBins(cancel);
        var driverStore = await EnumerateDriverStoreAsync(cancel).ConfigureAwait(false);
        return new ExtendedSystemEstimate(_clock.GetUtcNow(), windowsOld, recycleBins, driverStore);
    }

    /// <summary>
    /// Parses the text output of <c>pnputil.exe /enum-drivers</c> (English and Chinese localized labels).
    /// </summary>
    public static IReadOnlyList<DriverStorePackageInfo> ParsePnputilEnumDrivers(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return [];
        }

        var results = new List<DriverStorePackageInfo>();
        string? published = null;
        string original = "";
        string provider = "";
        string className = "";
        string version = "";
        string signer = "";
        string? classGuid = null;

        void Flush()
        {
            if (!string.IsNullOrWhiteSpace(published))
            {
                results.Add(new DriverStorePackageInfo(
                    PublishedName: published,
                    OriginalName: original,
                    ProviderName: provider,
                    ClassName: className,
                    DriverVersion: version,
                    SignerName: signer,
                    ClassGuid: classGuid));
            }

            published = null;
            original = "";
            provider = "";
            className = "";
            version = "";
            signer = "";
            classGuid = null;
        }

        foreach (var rawLine in output.Split(["\r\n", "\n", "\r"], StringSplitOptions.None))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
            {
                Flush();
                continue;
            }

            var colon = line.IndexOf(':');
            if (colon <= 0)
            {
                continue;
            }

            var key = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();

            if (MatchesAny(key, "Published Name", "发布名称", "發佈名稱"))
            {
                if (published is not null)
                {
                    Flush();
                }

                published = value;
            }
            else if (MatchesAny(key, "Original Name", "原始名称", "原始名稱"))
            {
                original = value;
            }
            else if (MatchesAny(key, "Provider Name", "提供程序名称", "提供者名稱"))
            {
                provider = value;
            }
            else if (MatchesAny(key, "Class Name", "类名", "類別名稱"))
            {
                className = value;
            }
            else if (MatchesAny(key, "Class GUID", "类 GUID", "類別 GUID"))
            {
                classGuid = value.Length > 0 ? value : null;
            }
            else if (MatchesAny(key, "Driver Version", "驱动程序版本", "驅動程式版本"))
            {
                version = value;
            }
            else if (MatchesAny(key, "Signer Name", "签名者名称", "簽署者名稱"))
            {
                signer = value;
            }
        }

        Flush();
        return results;
    }

    private static bool MatchesAny(string key, string en, string zhHans, string zhHant) =>
        string.Equals(key, en, StringComparison.OrdinalIgnoreCase)
        || string.Equals(key, zhHans, StringComparison.Ordinal)
        || string.Equals(key, zhHant, StringComparison.Ordinal);

    private static string DefaultWindowsOldPath()
    {
        var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var root = Path.GetPathRoot(winDir);
        return string.IsNullOrWhiteSpace(root) ? @"C:\Windows.old" : Path.Combine(root, "Windows.old");
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunPnputilDefaultAsync(CancellationToken cancel)
    {
        var exePath = Path.Combine(Environment.SystemDirectory, "pnputil.exe");
        if (!File.Exists(exePath))
        {
            throw new FileNotFoundException("pnputil.exe was not found in the system directory.", exePath);
        }

        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("/enum-drivers");

        using var process = Process.Start(psi)
            ?? throw new IOException("Failed to start pnputil.exe.");

        try
        {
            // Drain stdout and stderr concurrently to avoid pipe-buffer deadlocks.
            var stdOutTask = process.StandardOutput.ReadToEndAsync(cancel);
            var stdErrTask = process.StandardError.ReadToEndAsync(cancel);
            await Task.WhenAll(stdOutTask, stdErrTask).ConfigureAwait(false);
            await process.WaitForExitAsync(cancel).ConfigureAwait(false);

            return (process.ExitCode, await stdOutTask.ConfigureAwait(false), await stdErrTask.ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
            }

            throw;
        }
    }
}
