using Vela.Backend;

/// <summary>Watch the manifest graph, including path dependencies outside the current project.</summary>
internal sealed class ProjectWatchers(string target, bool singleFile, SemaphoreSlim signal) : IDisposable
{
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly Dictionary<string, FileSystemWatcher> _watchers = new(Paths);
    public int Count => _watchers.Count;

    public void Refresh()
    {
        var roots = new HashSet<string>(Paths) { singleFile ? Path.GetDirectoryName(target)! : target };
        if (!singleFile)
        {
            Observe(target);
            var graph = VelaPackageResolver.Resolve(target, writeLockFile: false);
            roots.UnionWith(graph.Packages.Select(package => package.RootDirectory));
        }

        foreach (var root in _watchers.Keys.Except(roots, Paths).ToArray())
        {
            _watchers[root].Dispose();
            _watchers.Remove(root);
        }

        foreach (var root in roots)
        {
            Observe(root);
        }
    }

    private void Observe(string root)
    {
        if (!_watchers.ContainsKey(root))
        {
            var watcher = new FileSystemWatcher(root)
            {
                IncludeSubdirectories = !singleFile,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                Filter = singleFile ? Path.GetFileName(target) : "*"
            };
            _watchers.Add(root, watcher);
            watcher.Changed += Changed;
            watcher.Created += Changed;
            watcher.Deleted += Changed;
            watcher.Renamed += (_, change) =>
            {
                if (Relevant(change.OldFullPath) || Relevant(change.FullPath))
                {
                    Notify();
                }
            };
            watcher.Error += (_, _) => Notify();
            watcher.EnableRaisingEvents = true;
        }
    }

    private bool Relevant(string path) => singleFile ? Paths.Equals(path, target) : VelaWatchFilter.IsRelevant(path);

    private void Changed(object sender, FileSystemEventArgs change)
    {
        if (Relevant(change.FullPath))
        {
            Notify();
        }
    }

    private void Notify()
    {
        try
        {
            signal.Release();
        }
        catch (SemaphoreFullException)
        {
            // A previous write has already scheduled the next build.
        }
        catch (ObjectDisposedException)
        {
            // Ctrl+C can dispose the signal during a callback.
        }
    }

    public void Dispose()
    {
        foreach (var watcher in _watchers.Values)
        {
            watcher.Dispose();
        }
    }
}
