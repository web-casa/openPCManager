using System.IO.Enumeration;

namespace OpenPCManager.Core.Scan;

/// <summary>Walks the folders the rules name and records what is there. It reads and nothing else.</summary>
/// <param name="folder">Turns a token such as %LocalAppData% into the current user's folder.</param>
/// <param name="applies">Says whether a rule is for this PC, for example whether its program is installed.</param>
public sealed class Scanner(IFileReader reader, Func<string, string?> folder, TimeProvider clock, Func<ScanRule, bool>? applies = null)
{
    public ScanSnapshot Scan(
        IReadOnlyList<ScanRule> rules, string user, string rulesVersion, CancellationToken cancel = default,
        IProgress<ScanProgress>? progress = null)
    {
        var walk = new Walk(reader, clock.GetUtcNow(), progress, cancel);
        foreach (var rule in rules)
        {
            if (cancel.IsCancellationRequested)
            {
                break;
            }

            if (applies?.Invoke(rule) == false)
            {
                continue;
            }

            var places = new List<Place>();
            foreach (var target in rule.Targets)
            {
                if (Expand(target.Root) is { } path)
                {
                    var token = target.Root[..target.Root.IndexOf('\\')];
                    places.Add(new(target, new ScanBase(token, folder(token)!), path));
                }
                else
                {
                    walk.Skipped.Add(new(target.Root, SkipReason.Unreadable));
                }
            }

            walk.Rule(rule, places);
        }

        return walk.Finish(user, rulesVersion, cancel.IsCancellationRequested);
    }

    /// <summary>
    /// Null unless the root is a known folder followed by a folder name that says enough (see
    /// <see cref="ScanRules.NamesEnough"/>), so a rule can never cover everything in a known folder.
    /// </summary>
    public string? Expand(string root)
    {
        var parts = root.Split('\\');
        if (parts.Length < 2 || parts[0] is not ['%', .., '%'] || folder(parts[0]) is not { Length: > 0 } start
            || !Path.IsPathFullyQualified(start)
            || !ScanRules.NamesEnough(parts[1])
            || parts.Skip(1).Any(p => p.Length == 0 || p is "." or ".." || p.IndexOfAny(['/', ':']) >= 0))
        {
            return null;
        }

        return Path.Join([start, .. parts.Skip(1)]);
    }

    private static readonly char[] Wildcards = ['*', '?'];

    /// <summary>One target of a rule, with its path still possibly holding wildcards.</summary>
    private sealed record Place(ScanTarget Target, ScanBase Base, string Path);

    private sealed class Walk(IFileReader reader, DateTimeOffset now, IProgress<ScanProgress>? progress, CancellationToken cancel)
    {
        private const int ReportEvery = 500;
        private int _seen;
        private readonly List<(ScanRule Rule, List<ScanBase> Bases, List<(string Path, FileFacts Facts)> Files)> _found = [];
        private readonly HashSet<string> _paths = new(StringComparer.OrdinalIgnoreCase);

        public List<Skipped> Skipped { get; } = [];

        public void Rule(ScanRule rule, IReadOnlyList<Place> places)
        {
            progress?.Report(new(rule.Id, _seen));
            var bases = new List<ScanBase>();
            var files = new List<(string, FileFacts)>();
            _found.Add((rule, bases, files));
            foreach (var place in places)
            {
                foreach (var root in Matching(place))
                {
                    if (!Listable(root))
                    {
                        continue;
                    }

                    if (!bases.Contains(place.Base))
                    {
                        bases.Add(place.Base);
                    }

                    Folder(rule, place.Target, root, files);
                }
            }
        }

        // The folders a path with wildcards stands for. A link is never one of them.
        private IEnumerable<string> Matching(Place place)
        {
            var below = place.Path[place.Base.Path.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
            IReadOnlyList<string> found = [place.Base.Path];
            foreach (var name in below)
            {
                if (name.IndexOfAny(Wildcards) < 0)
                {
                    found = found.Select(d => Path.Join(d, name)).ToList();
                    continue;
                }

                var next = new List<string>();
                foreach (var directory in found)
                {
                    if (cancel.IsCancellationRequested || !Listable(directory)
                        || Try(directory, () => reader.List(directory)) is not { } entries)
                    {
                        continue;
                    }

                    foreach (var entry in entries.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                        .Where(e => FileSystemName.MatchesSimpleExpression(name, e.Name)))
                    {
                        var path = Path.Join(directory, entry.Name);
                        if (entry.Kind == EntryKind.Directory)
                        {
                            next.Add(path);
                        }
                        else if (entry.Kind == EntryKind.ReparsePoint)
                        {
                            Skipped.Add(new(path, SkipReason.Link));
                        }
                    }
                }

                found = next;
            }

            return found;
        }

        private bool Listable(string directory)
        {
            switch (reader.Probe(directory))
            {
                case RootState.Directory:
                    return true;
                case RootState.ReparsePoint:
                    Skipped.Add(new(directory, SkipReason.Link));
                    break;
                case RootState.AccessDenied:
                    Skipped.Add(new(directory, SkipReason.AccessDenied));
                    break;
                case RootState.Unreadable:
                    Skipped.Add(new(directory, SkipReason.Unreadable));
                    break;
            }

            // A missing folder means the program is not installed: nothing to report.
            return false;
        }

        private void Folder(ScanRule rule, ScanTarget target, string root, List<(string, FileFacts)> files)
        {
            var patterns = target.Pattern.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var oldEnough = now.UtcDateTime.AddDays(-rule.MinAgeDays);
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.TryPop(out var directory))
            {
                if (cancel.IsCancellationRequested || Try(directory, () => reader.List(directory)) is not { } entries)
                {
                    continue;
                }

                var below = new List<string>();
                foreach (var entry in entries.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
                {
                    if (cancel.IsCancellationRequested)
                    {
                        break;
                    }

                    var path = Path.Join(directory, entry.Name);
                    switch (entry.Kind)
                    {
                        case EntryKind.ReparsePoint:
                            Skipped.Add(new(path, SkipReason.Link));
                            break;
                        case EntryKind.CloudOnly:
                            Skipped.Add(new(path, SkipReason.CloudOnly));
                            break;
                        case EntryKind.Directory when target.Recurse:
                            below.Add(path);
                            break;
                        case EntryKind.File when patterns.Any(p => FileSystemName.MatchesSimpleExpression(p, entry.Name))
                            && (rule.MinAgeDays == 0 || entry.ModifiedUtc <= oldEnough)
                            && !_paths.Contains(path):
                            if (Try(path, () => reader.Identify(path)) is { } facts)
                            {
                                _paths.Add(path);
                                files.Add((path, facts));
                                if (++_seen % ReportEvery == 0)
                                {
                                    progress?.Report(new(rule.Id, _seen));
                                }
                            }

                            break;
                    }
                }

                // Pushed in reverse so folders are visited in name order.
                for (var i = below.Count - 1; i >= 0; i--)
                {
                    pending.Push(below[i]);
                }
            }
        }

        public ScanSnapshot Finish(string user, string rulesVersion, bool cancelled)
        {
            var counted = new HashSet<FileIdentity>();
            var candidates = new List<ScanCandidate>();
            foreach (var (rule, bases, files) in _found)
            {
                var names = files.GroupBy(f => f.Facts.Identity).ToDictionary(g => g.Key, g => g.Count());
                var freed = new HashSet<FileIdentity>();
                var listed = files.Select(f => new ScannedFile(
                    f.Path,
                    f.Facts,
                    counted.Add(f.Facts.Identity),
                    f.Facts.Links > 0 && names[f.Facts.Identity] >= f.Facts.Links && freed.Add(f.Facts.Identity))).ToList();
                if (listed.Count > 0)
                {
                    candidates.Add(new(rule, bases, listed));
                }
            }

            var status = cancelled ? ScanStatus.Cancelled
                : Skipped.Any(s => s.Reason is SkipReason.AccessDenied or SkipReason.Vanished or SkipReason.Unreadable) ? ScanStatus.Partial
                : ScanStatus.Complete;
            return new(Guid.NewGuid(), now, user, rulesVersion, status, candidates, Skipped);
        }

        private T? Try<T>(string path, Func<T> read)
            where T : class
        {
            try
            {
                return read();
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                Skipped.Add(new(path, SkipReason.Vanished));
            }
            catch (UnauthorizedAccessException)
            {
                Skipped.Add(new(path, SkipReason.AccessDenied));
            }
            catch (LinkedPathException)
            {
                Skipped.Add(new(path, SkipReason.Link));
            }
            catch (IOException)
            {
                Skipped.Add(new(path, SkipReason.Unreadable));
            }

            return null;
        }
    }
}
