using System.Collections.Concurrent;

namespace TinyExplorer;

// Which folders are the root of a git working tree (they hold .git), found off the UI thread: a folder on a
// slow or offline drive must not hold up the list. Used on the UI thread.
internal static class GitFolders
{
    private static readonly HashSet<string> roots = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentQueue<string> queue = new();
    private static readonly ConcurrentDictionary<string, bool> queued = new(StringComparer.OrdinalIgnoreCase);
    private static SynchronizationContext? ui;
    private static int checking;

    // Raised on the UI thread when folders were found to have become, or stopped being, working trees.
    internal static event Action? Changed;

    // What was last found; a folder not checked yet counts as no working tree.
    internal static bool Contains(string path) => roots.Count > 0 && roots.Contains(Path.TrimEndingDirectorySeparator(path));

    // Looks at the folder again, so a "git init" or a deleted .git shows the next time the folder is listed.
    internal static void Check(string path)
    {
        ui ??= SynchronizationContext.Current;
        path = Path.TrimEndingDirectorySeparator(path);
        if (!queued.TryAdd(path, true))
            return;
        queue.Enqueue(path);
        if (Interlocked.Exchange(ref checking, 1) == 0)
            ThreadPool.QueueUserWorkItem(_ => CheckQueued());
    }

    private static void CheckQueued()
    {
        while (true)
        {
            var found = new List<(string Path, bool IsRoot)>();
            while (queue.TryDequeue(out string? path))
            {
                queued.TryRemove(path, out _);
                bool isRoot;
                try
                {
                    isRoot = GitSync.IsRepositoryRoot(path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    isRoot = false;
                }
                found.Add((path, isRoot));
            }
            if (found.Count > 0)
                Post(() => Apply(found));

            Volatile.Write(ref checking, 0);
            // A folder queued after the queue looked empty, and before the flag was cleared, is checked here.
            if (queue.IsEmpty || Interlocked.Exchange(ref checking, 1) != 0)
                return;
        }
    }

    private static void Post(Action action)
    {
        if (ui is { } context)
            context.Post(_ => action(), null);
        else
            action();
    }

    private static void Apply(List<(string Path, bool IsRoot)> found)
    {
        bool changed = false;
        foreach ((string path, bool isRoot) in found)
            changed |= isRoot ? roots.Add(path) : roots.Remove(path);
        if (changed)
            Changed?.Invoke();
    }
}
