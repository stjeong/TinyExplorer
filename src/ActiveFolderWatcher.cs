using System.Diagnostics;
using System.Security;

namespace TinyExplorer;

internal sealed class ActiveFolderWatcher : IDisposable
{
    private static readonly TimeSpan QuietPeriod = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan MaximumDelay = TimeSpan.FromSeconds(3);
    private readonly Control owner;
    private readonly object gate = new();
    private readonly System.Threading.Timer timer;
    private FileSystemWatcher? watcher;
    private Action? refresh;
    private bool pending;
    private long firstChange;
    private long lastChange;
    private long ignoreUntil;

    // Drops the changes the app has just made and already shown, such as deleted rows it removed itself,
    // including the notices for them still on their way.
    internal void IgnoreChangesFor(TimeSpan period)
    {
        lock (gate)
        {
            ignoreUntil = Stopwatch.GetTimestamp() + (long)(period.TotalSeconds * Stopwatch.Frequency);
            pending = false;
            timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    internal ActiveFolderWatcher(Control owner)
    {
        this.owner = owner;
        timer = new System.Threading.Timer(_ => Flush());
    }

    internal void Watch(string? path, Action? onRefresh)
    {
        Stop();
        if (path is null)
            return;

        try
        {
            var next = new FileSystemWatcher(path)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName |
                    NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.Attributes
            };
            next.Changed += OnChange;
            next.Created += OnChange;
            next.Deleted += OnChange;
            next.Renamed += OnChange;
            next.Error += (sender, _) => QueueChange(sender);
            lock (gate)
            {
                watcher = next;
                refresh = onRefresh;
            }
            next.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or SecurityException)
        {
            Stop();
            Debug.WriteLine(ex);
        }
    }

    private void OnChange(object sender, FileSystemEventArgs e) => QueueChange(sender);

    private void QueueChange(object? source)
    {
        lock (gate)
        {
            if (watcher is null || watcher != source)
                return;
            if (Stopwatch.GetTimestamp() < ignoreUntil)
                return;

            lastChange = Stopwatch.GetTimestamp();
            if (!pending)
            {
                firstChange = lastChange;
                pending = true;
            }
            timer.Change(TimeUntilRefresh(lastChange), Timeout.InfiniteTimeSpan);
        }
    }

    private TimeSpan TimeUntilRefresh(long now)
    {
        TimeSpan quietRemaining = QuietPeriod - Stopwatch.GetElapsedTime(lastChange, now);
        TimeSpan maximumRemaining = MaximumDelay - Stopwatch.GetElapsedTime(firstChange, now);
        return TimeSpan.FromMilliseconds(Math.Max(0, Math.Ceiling(Math.Min(quietRemaining.TotalMilliseconds,
            maximumRemaining.TotalMilliseconds))));
    }

    private void Flush()
    {
        FileSystemWatcher source;
        Action? callback;
        lock (gate)
        {
            if (!pending || watcher is null)
                return;

            TimeSpan remaining = TimeUntilRefresh(Stopwatch.GetTimestamp());
            if (remaining > TimeSpan.Zero)
            {
                timer.Change(remaining, Timeout.InfiniteTimeSpan);
                return;
            }

            pending = false;
            source = watcher;
            callback = refresh;
        }

        try
        {
            owner.BeginInvoke(() =>
            {
                lock (gate)
                {
                    if (watcher != source)
                        return;
                }
                callback?.Invoke();
            });
        }
        catch (InvalidOperationException)
        {
            // The form's handle was destroyed before the refresh could be posted.
        }
    }

    private void Stop()
    {
        FileSystemWatcher? previous;
        lock (gate)
        {
            previous = watcher;
            watcher = null;
            refresh = null;
            pending = false;
        }
        previous?.Dispose();
    }

    public void Dispose()
    {
        Stop();
        timer.Dispose();
    }
}
