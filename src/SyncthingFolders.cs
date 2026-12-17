using System.Diagnostics;
using System.Xml;
using System.Xml.Linq;

namespace TinyExplorer;

// The folders Syncthing shares with other devices while it is running, read from its configuration file.
// Used on the UI thread; only the reading happens off it.
internal static class SyncthingFolders
{
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(10);
    private static HashSet<string> paths = new(StringComparer.OrdinalIgnoreCase);
    private static long? checkedAt;
    private static bool checking;

    internal static event Action? Changed;

    internal static bool Contains(string path) => paths.Count > 0 && paths.Contains(Path.TrimEndingDirectorySeparator(path));

    // Looks again, at most every ten seconds, so starting or stopping Syncthing or sharing another folder shows.
    internal static async void Refresh()
    {
        if (checking || (checkedAt is { } last && Stopwatch.GetElapsedTime(last) < CacheLifetime))
            return;

        checking = true;
        try
        {
            if (await Task.Run(Read) is { } found && !paths.SetEquals(found))
            {
                paths = found;
                Changed?.Invoke();
            }
        }
        finally
        {
            checkedAt = Stopwatch.GetTimestamp();
            checking = false;
        }
    }

    // Null when the configuration cannot be read now, which leaves the folders as they were.
    private static HashSet<string>? Read()
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!IsRunning())
            return found;
        try
        {
            string config = Path.Combine(ConfigurationFolder(), "config.xml");
            if (!File.Exists(config))
                return found;

            using var file = new FileStream(config, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            foreach (XElement folder in XDocument.Load(file).Root?.Elements("folder") ?? [])
            {
                // This device is listed too, so a folder shared with nobody has one.
                if (folder.Elements("device").Count() < 2 || folder.Attribute("path")?.Value is not { Length: > 0 } path)
                    continue;
                if (path == "~" || path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith(@"~\", StringComparison.Ordinal))
                    path = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + path[1..];
                if (Path.IsPathFullyQualified(path))
                    found.Add(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)));
            }
            return found;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException or ArgumentException)
        {
            Debug.WriteLine(ex);
            return null;
        }
    }

    private static bool IsRunning()
    {
        Process[] processes = Process.GetProcessesByName("syncthing");
        foreach (Process process in processes)
            process.Dispose();
        return processes.Length > 0;
    }

    // Syncthing's own order: the environment variables, then its default place.
    private static string ConfigurationFolder()
    {
        foreach (string variable in new[] { "STCONFDIR", "STHOMEDIR" })
        {
            if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } folder)
                return folder;
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Syncthing");
    }

    // The folder icon with a badge in its lower right corner: three joined dots, the usual sign for sharing.
    internal static Bitmap? LoadIcon(int size)
    {
        if (ShellIcons.LoadFolder(size) is not { } icon)
            return null;

        using Graphics graphics = Graphics.FromImage(icon);
        graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
        float badge = size * 0.62f;
        graphics.TranslateTransform(size - badge, size - badge);
        graphics.ScaleTransform(badge, badge);
        using var ring = new SolidBrush(Color.White);
        using var disc = new SolidBrush(Color.FromArgb(0, 120, 212));
        graphics.FillEllipse(ring, 0, 0, 1, 1);
        graphics.FillEllipse(disc, 0.07f, 0.07f, 0.86f, 0.86f);
        using var line = new Pen(Color.White, 0.08f);
        PointF left = new(0.32f, 0.5f), top = new(0.65f, 0.31f), bottom = new(0.65f, 0.69f);
        graphics.DrawLine(line, left, top);
        graphics.DrawLine(line, left, bottom);
        foreach (PointF dot in new[] { left, top, bottom })
            graphics.FillEllipse(ring, dot.X - 0.115f, dot.Y - 0.115f, 0.23f, 0.23f);
        return icon;
    }
}
