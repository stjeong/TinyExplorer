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

    // Whether the folder or one of the folders above it is shared, so Syncthing already syncs what is in it.
    internal static bool ContainsOrIsInside(string path)
    {
        if (paths.Count == 0)
            return false;
        for (string? folder = Path.TrimEndingDirectorySeparator(path); !string.IsNullOrEmpty(folder);
             folder = Path.GetDirectoryName(folder))
        {
            if (paths.Contains(Path.TrimEndingDirectorySeparator(folder)))
                return true;
        }
        return false;
    }

    // After a folder was added here: reads the configuration again now, not when the ten seconds are up.
    internal static void RefreshNow()
    {
        checkedAt = null;
        Refresh();
    }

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

    internal static bool IsRunning()
    {
        Process[] processes = Process.GetProcessesByName("syncthing");
        foreach (Process process in processes)
            process.Dispose();
        return processes.Length > 0;
    }

    // Syncthing's own order: the environment variables, then its default place.
    internal static string ConfigurationFolder()
    {
        foreach (string variable in new[] { "STCONFDIR", "STHOMEDIR" })
        {
            if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } folder)
                return folder;
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Syncthing");
    }
}
