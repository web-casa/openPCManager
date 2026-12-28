using System.Diagnostics;
using OpenPCManager.Core.Diagnostics;

namespace OpenPCManager.Windows;

/// <summary>
/// Strictly read-only Windows inspector for installed dev toolchains, WSL/Docker VHDX sizes,
/// and rebuildable developer cache folders. Never modifies or deletes any files.
/// </summary>
public sealed class DevEnvInspector : IDevEnvInspector
{
    private const int MaxFilesPerCacheFolder = 150_000;
    private const int ProbeTimeoutMs = 2_000;

    private static readonly (string Name, string Exe, string VersionArg)[] ToolSpecs =
    [
        (".NET SDK", "dotnet.exe", "--version"),
        ("Node.js", "node.exe", "--version"),
        ("npm", "npm.cmd", "--version"),
        ("pnpm", "pnpm.cmd", "--version"),
        ("Python", "python.exe", "--version"),
        ("Java", "java.exe", "-version"),
        ("Go", "go.exe", "version"),
        ("Cargo (Rust)", "cargo.exe", "--version"),
        ("Git", "git.exe", "--version"),
        ("Docker CLI", "docker.exe", "--version"),
    ];

    public Task<DevEnvSnapshot> InspectAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => InspectCore(cancellationToken), cancellationToken);

    private static DevEnvSnapshot InspectCore(CancellationToken ct)
    {
        var safePathDirs = GetSafePathDirectories();
        var runtimes = new List<DevRuntimeInfo>(ToolSpecs.Length);
        foreach (var (name, exe, arg) in ToolSpecs)
        {
            ct.ThrowIfCancellationRequested();
            var located = LocateExecutable(safePathDirs, exe);
            if (located is null)
            {
                runtimes.Add(new DevRuntimeInfo(name, exe, false, null, null));
                continue;
            }

            var ver = ProbeVersion(located, arg, ct);
            runtimes.Add(new DevRuntimeInfo(name, exe, true, ver, located));
        }

        var vhdxs = LocateVirtualDisks(ct);
        var caches = MeasureCaches(ct);
        return new DevEnvSnapshot(
            ScannedAtUtc: DateTimeOffset.UtcNow,
            Runtimes: runtimes,
            VirtualDisks: vhdxs,
            Caches: caches,
            TotalVirtualDiskBytes: vhdxs.Sum(v => v.Bytes),
            TotalCacheBytes: caches.Sum(c => c.Bytes));
    }

    private static List<string> GetSafePathDirectories()
    {
        var result = new List<string>();
        var rawPath = Environment.GetEnvironmentVariable("PATH") ?? "";
        var tempDir = Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\', '/');
        var downloadsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in rawPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var expanded = Environment.ExpandEnvironmentVariables(part.Trim().Trim('"'));
                if (!Path.IsPathFullyQualified(expanded) || !Directory.Exists(expanded))
                {
                    continue;
                }

                var full = Path.GetFullPath(expanded).TrimEnd('\\', '/');
                if (full.StartsWith(@"\\", StringComparison.Ordinal)
                    || full.StartsWith(tempDir, StringComparison.OrdinalIgnoreCase)
                    || full.StartsWith(downloadsDir, StringComparison.OrdinalIgnoreCase)
                    || IsReparsePoint(full))
                {
                    continue;
                }

                if (seen.Add(full))
                {
                    result.Add(full);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
            }
        }

        return result;
    }

    private static string? LocateExecutable(List<string> dirs, string fileName)
    {
        foreach (var dir in dirs)
        {
            try
            {
                var candidate = Path.Combine(dir, fileName);
                if (File.Exists(candidate) && !IsReparsePoint(candidate))
                {
                    return candidate;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
            }
        }

        return null;
    }

    private static string? ProbeVersion(string exePath, string arg, CancellationToken ct)
    {
        try
        {
            var isCmd = exePath.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
                || exePath.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
            var psi = new ProcessStartInfo
            {
                FileName = isCmd ? "cmd.exe" : exePath,
                Arguments = isCmd ? $"/c \"\"{exePath}\" {arg}\"" : arg,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return null;
            }

            if (!proc.WaitForExit(ProbeTimeoutMs))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return null;
            }

            ct.ThrowIfCancellationRequested();
            var output = (proc.StandardOutput.ReadToEnd() + "\n" + proc.StandardError.ReadToEnd()).Trim();
            var firstLine = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
            return string.IsNullOrWhiteSpace(firstLine) ? null : (firstLine.Length > 80 ? firstLine[..80] : firstLine);
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    private static List<VirtualDiskInfo> LocateVirtualDisks(CancellationToken ct)
    {
        var list = new List<VirtualDiskInfo>();
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(localAppData))
        {
            return list;
        }

        // 1. WSL under %LocalAppData%\wsl\*\ext4.vhdx
        var wslDir = Path.Combine(localAppData, "wsl");
        TryCollectVhdx(wslDir, "WSL", "wsl --shutdown", 2, list, ct);

        // 2. WSL Store distros under %LocalAppData%\Packages\*\LocalState\ext4.vhdx
        var packagesDir = Path.Combine(localAppData, "Packages");
        if (Directory.Exists(packagesDir) && !IsReparsePoint(packagesDir))
        {
            try
            {
                foreach (var pkg in Directory.EnumerateDirectories(packagesDir))
                {
                    ct.ThrowIfCancellationRequested();
                    if (IsReparsePoint(pkg)) continue;
                    var vhdx = Path.Combine(pkg, "LocalState", "ext4.vhdx");
                    TryAddVhdxFile(vhdx, "WSL", Path.GetFileName(pkg), "wsl --shutdown", list);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        // 3. Docker Desktop WSL data disks
        var dockerWslDir = Path.Combine(localAppData, "Docker", "wsl");
        TryCollectVhdx(dockerWslDir, "Docker", "docker system df", 3, list, ct);

        return list
            .DistinctBy(v => v.Path, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(v => v.Bytes)
            .ToList();
    }

    private static void TryCollectVhdx(string root, string source, string cmd, int maxDepth, List<VirtualDiskInfo> target, CancellationToken ct)
    {
        if (!Directory.Exists(root) || IsReparsePoint(root) || maxDepth < 0)
        {
            return;
        }

        try
        {
            foreach (var file in Directory.EnumerateFiles(root, "*.vhdx"))
            {
                ct.ThrowIfCancellationRequested();
                TryAddVhdxFile(file, source, Path.GetFileName(Path.GetDirectoryName(file) ?? file), cmd, target);
            }

            if (maxDepth > 0)
            {
                foreach (var sub in Directory.EnumerateDirectories(root))
                {
                    if (!IsReparsePoint(sub))
                    {
                        TryCollectVhdx(sub, source, cmd, maxDepth - 1, target, ct);
                    }
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void TryAddVhdxFile(string path, string source, string name, string cmd, List<VirtualDiskInfo> target)
    {
        try
        {
            if (!File.Exists(path) || IsReparsePoint(path))
            {
                return;
            }

            var attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.Offline) != 0)
            {
                return;
            }

            var info = new FileInfo(path);
            target.Add(new VirtualDiskInfo(source, name, path, info.Length, cmd));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static List<DevCacheFolderInfo> MeasureCaches(CancellationToken ct)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var specs = new (string Id, string Name, string Path)[]
        {
            ("nuget", "NuGet Packages", Path.Combine(profile, ".nuget", "packages")),
            ("npm", "npm Cache", Path.Combine(local, "npm-cache")),
            ("pnpm", "pnpm Store", Path.Combine(local, "pnpm", "store")),
            ("pip", "pip Cache", Path.Combine(local, "pip", "Cache")),
            ("uv", "uv Cache", Path.Combine(local, "uv", "cache")),
            ("poetry", "Poetry Cache", Path.Combine(local, "pypoetry", "Cache")),
            ("gradle", "Gradle Caches", Path.Combine(profile, ".gradle", "caches")),
            ("cargo", "Cargo Registry", Path.Combine(profile, ".cargo", "registry", "cache")),
            ("ruff", "Ruff Cache", Path.Combine(local, "ruff", "cache")),
            ("turbo", "Turbo Cache", Path.Combine(local, "turbo", "cache")),
            ("scoop", "Scoop Cache", Path.Combine(profile, "scoop", "cache")),
        };

        var results = new List<DevCacheFolderInfo>(specs.Length);
        foreach (var (id, name, path) in specs)
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(path) || IsReparsePoint(path))
            {
                results.Add(new DevCacheFolderInfo(id, name, path, 0, 0, Exists: false, IsRebuildable: true));
                continue;
            }

            var (bytes, count) = SumFolderSafe(path, ct);
            results.Add(new DevCacheFolderInfo(id, name, path, bytes, count, Exists: true, IsRebuildable: true));
        }

        return results.OrderByDescending(c => c.Exists).ThenByDescending(c => c.Bytes).ToList();
    }

    private static (long Bytes, int Files) SumFolderSafe(string root, CancellationToken ct)
    {
        long total = 0;
        var files = 0;
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0 && files < MaxFilesPerCacheFolder)
        {
            ct.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            try
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(dir))
                {
                    if (files >= MaxFilesPerCacheFolder) break;
                    FileAttributes attrs;
                    try { attrs = File.GetAttributes(entry); }
                    catch { continue; }

                    if ((attrs & FileAttributes.ReparsePoint) != 0 || (attrs & FileAttributes.Offline) != 0)
                    {
                        continue;
                    }

                    if ((attrs & FileAttributes.Directory) != 0)
                    {
                        stack.Push(entry);
                    }
                    else
                    {
                        try
                        {
                            total += new FileInfo(entry).Length;
                            files++;
                        }
                        catch { }
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        return (total, files);
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return true;
        }
    }
}
