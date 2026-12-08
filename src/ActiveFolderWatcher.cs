using System.Diagnostics;
using System.Security;

namespace TinyExplorer;

internal sealed class ActiveFolderWatcher : IDisposable
{
    // The view reloads only once the folder has been quiet this long. While changes keep coming (a long copy,
    // a log being written) it waits, however long that takes; the user can still refresh by hand meanwhile.
    private static readonly TimeSpan QuietPeriod = TimeSpan.FromMilliseconds(500);
    private readonly Control owner;
    private readonly object gate = new();
    private readonly System.Threading.Timer timer;
    private FileSystemWatcher? watcher;
    private Action? refresh;
    private bool pending;
    private long lastChange;
    private long ignoreUntil;

    // Raised on the owner's UI thread when changes start waiting for the folder to go quiet (true)
    // and when that wait ends (false), so the window can show that the folder is still changing.
    internal event Action<bool>? PendingChanged;

    // Drops the changes the app has just made and already shown, such as deleted rows it removed itself,
    // including the notices for them still on their way.
    internal void IgnoreChangesFor(TimeSpan period)
    {
        lock (gate)
        {
            ignoreUntil = Stopwatch.GetTimestamp() + (long)(period.TotalSeconds * Stopwatch.Frequency);
            SetPending(false);
            timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    // Called under the gate.
    private void SetPending(bool value)
    {
        if (pending == value)
            return;

        pending = value;
        if (PendingChanged is not { } handler || !owner.IsHandleCreated)
            return;
        try
        {
            // Posted rather than invoked: this runs under the gate, often on a watcher thread.
            owner.BeginInvoke(() => handler(value));
        }
        catch (InvalidOperationException)
        {
            // The form's handle was destroyed in the meantime.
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
            SetPending(true);
            timer.Change(TimeUntilRefresh(lastChange), Timeout.InfiniteTimeSpan);
        }
    }

    private TimeSpan TimeUntilRefresh(long now)
    {
        TimeSpan quietRemaining = QuietPeriod - Stopwatch.GetElapsedTime(lastChange, now);
        return TimeSpan.FromMilliseconds(Math.Max(0, Math.Ceiling(quietRemaining.TotalMilliseconds)));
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

            SetPending(false);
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
            SetPending(false);
        }
        previous?.Dispose();
    }

    public void Dispose()
    {
        Stop();
        timer.Dispose();
    }
}
