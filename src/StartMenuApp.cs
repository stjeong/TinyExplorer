using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace TinyExplorer;

// A program registered in the Start menu under a given name: a shortcut in a Start menu folder (a zip or
// installer setup), or a packaged app (MSIX), which has no file to start and is activated by its app ID.
internal sealed class StartMenuApp
{
    internal const string UNote = "uNote";

    private static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(30);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (StartMenuApp? App, DateTime Found)> Cache =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Refreshing =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly string? program;
    private readonly string? appId;

    private StartMenuApp(string? program, string? appId)
    {
        this.program = program;
        this.appId = appId;
    }

    // The app as last found, without waiting: searching the packaged apps takes over a second, so the search
    // runs in the background and is repeated after a while, so installing or removing the app shows without
    // restarting. Call it early (Prefetch) so the first menu already has the answer.
    internal static StartMenuApp? Find(string name)
    {
        bool known = Cache.TryGetValue(name, out var cached);
        if (!known || DateTime.UtcNow - cached.Found >= CacheLifetime)
            Refresh(name);
        return known ? cached.App : null;
    }

    internal static void Prefetch(string name) => Find(name);

    // Searches now, on the calling thread, which must be a single-threaded apartment.
    internal static StartMenuApp? FindNow(string name)
    {
        StartMenuApp? found = Lookup(name);
        Cache[name] = (found, DateTime.UtcNow);
        return found;
    }

    // Raised, on a background thread, with the name whose app was found, removed or changed since the last search.
    internal static event Action<string>? Changed;

    private static void Refresh(string name)
    {
        if (!Refreshing.TryAdd(name, true))
            return;

        // The shell's folders want a single-threaded apartment.
        var thread = new Thread(() =>
        {
            try
            {
                StartMenuApp? found = Lookup(name);
                bool changed = !Cache.TryGetValue(name, out var previous) || !SameApp(previous.App, found);
                Cache[name] = (found, DateTime.UtcNow);
                if (changed)
                    Changed?.Invoke(name);
            }
            finally
            {
                Refreshing.TryRemove(name, out _);
            }
        })
        { IsBackground = true, Name = "Start menu lookup" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private static StartMenuApp? Lookup(string name)
    {
        try
        {
            return FindShortcut(name) is { } target ? new StartMenuApp(target, null)
                : FindPackagedAppId(name) is { } id ? new StartMenuApp(null, id)
                : null;
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or InvalidCastException)
        {
            Debug.WriteLine(ex);
            return null;
        }
    }

    private static bool SameApp(StartMenuApp? first, StartMenuApp? second) =>
        first is null || second is null
            ? first is null && second is null
            : string.Equals(first.program, second.program, StringComparison.OrdinalIgnoreCase) &&
              string.Equals(first.appId, second.appId, StringComparison.OrdinalIgnoreCase);

    // The app's icon, as the Start menu shows it.
    internal Bitmap? LoadIcon(int size) => program is not null
        ? ShellIcons.LoadFile(program, size)
        : ShellThumbnails.LoadIcon(@"shell:AppsFolder\" + appId, size);

    // Starts the app, with the arguments given if any.
    internal void Start(params string[] arguments) => Start(TimeSpan.Zero, arguments);

    // Waits up to the time given for the program to finish, as a command passed on to its running instance does.
    internal void Start(TimeSpan wait, params string[] arguments)
    {
        if (program is not null)
        {
            var start = new ProcessStartInfo(program) { WorkingDirectory = Path.GetDirectoryName(program) ?? "" };
            foreach (string argument in arguments)
                start.ArgumentList.Add(argument);
            using var process = Process.Start(start);
            if (wait > TimeSpan.Zero)
                process?.WaitForExit(wait);
            return;
        }
        // A full-trust packaged app gets the arguments on its command line.
        Activate(string.Join(' ', arguments.Select(argument => argument.Contains(' ') ? $"\"{argument}\"" : argument)));
    }

    internal void Open(string file)
    {
        if (program is not null)
        {
            var start = new ProcessStartInfo(program) { WorkingDirectory = Path.GetDirectoryName(program) ?? "" };
            start.ArgumentList.Add(file);
            using var process = Process.Start(start);
            return;
        }

        // A full-trust packaged app gets the arguments on its command line.
        Activate($"\"{file}\"");
    }

    private void Activate(string arguments)
    {
        var manager = (IApplicationActivationManager)new ApplicationActivationManager();
        try
        {
            Marshal.ThrowExceptionForHR(manager.ActivateApplication(appId!, arguments, 0, out _));
        }
        finally
        {
            Marshal.ReleaseComObject(manager);
        }
    }

    // The program a "<name>.lnk" in the user's or the common Start menu starts.
    private static string? FindShortcut(string name)
    {
        foreach (var folder in new[] { Environment.SpecialFolder.StartMenu, Environment.SpecialFolder.CommonStartMenu })
        {
            string root = Environment.GetFolderPath(folder);
            if (root.Length == 0 || !Directory.Exists(root))
                continue;

            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive };
            foreach (string shortcut in Directory.EnumerateFiles(root, name + ".lnk", options))
            {
                if (ResolveShortcut(shortcut) is { } target && File.Exists(target))
                    return target;
            }
        }
        return null;
    }

    private static string? ResolveShortcut(string path)
    {
        var link = (IShellLinkW)new ShellLink();
        try
        {
            ((IPersistFile)link).Load(path, 0);
            var target = new StringBuilder(32768);
            link.GetPath(target, target.Capacity, 0, 0);
            return target.Length > 0 ? Environment.ExpandEnvironmentVariables(target.ToString()) : null;
        }
        finally
        {
            Marshal.ReleaseComObject(link);
        }
    }

    // The Start menu's Apps folder lists packaged apps by their app ID (family name!application).
    private static string? FindPackagedAppId(string name)
    {
        Guid appsFolder = new("1E87508D-89C2-42F0-8A7E-645A0F50CA58"); // FOLDERID_AppsFolder
        Guid itemId = typeof(IShellItem).GUID;
        if (SHGetKnownFolderItem(in appsFolder, 0, 0, in itemId, out IShellItem? folder) < 0 || folder is null)
            return null;

        IEnumShellItems? items = null;
        try
        {
            Guid enumHandler = new("94F60519-2850-4924-AA5A-D15E84868039"); // BHID_EnumItems
            Guid enumId = typeof(IEnumShellItems).GUID;
            if (folder.BindToHandler(0, in enumHandler, in enumId, out object? result) < 0 || result is not IEnumShellItems found)
                return null;

            items = found;
            while (items.Next(1, out IShellItem? item, out uint fetched) == 0 && fetched == 1 && item is not null)
            {
                try
                {
                    if (DisplayName(item, 0 /* SIGDN_NORMALDISPLAY */) is { } shown &&
                        string.Equals(shown, name, StringComparison.OrdinalIgnoreCase) &&
                        DisplayName(item, unchecked((int)0x80018001) /* SIGDN_PARENTRELATIVEPARSING */) is { } id &&
                        id.Contains('!'))
                    {
                        // A packaged app's name in the folder is its app ID; a shortcut's is a path.
                        return id;
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(item);
                }
            }
            return null;
        }
        finally
        {
            if (items is not null)
                Marshal.ReleaseComObject(items);
            Marshal.ReleaseComObject(folder);
        }
    }

    private static string? DisplayName(IShellItem item, int form)
    {
        if (item.GetDisplayName(form, out nint text) < 0 || text == 0)
            return null;
        try
        {
            return Marshal.PtrToStringUni(text);
        }
        finally
        {
            Marshal.FreeCoTaskMem(text);
        }
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(nint bindContext, in Guid handler, in Guid id,
            [MarshalAs(UnmanagedType.Interface)] out object? result);
        void GetParent();
        [PreserveSig] int GetDisplayName(int form, out nint name);
    }

    [ComImport, Guid("70629033-E363-4A28-A567-0DB78006E6D7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumShellItems
    {
        [PreserveSig] int Next(uint count, out IShellItem? item, out uint fetched);
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int length, nint findData, uint flags);
    }

    [ComImport, Guid("0000010B-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        void GetClassID(out Guid id);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string file, uint mode);
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink;

    [ComImport, Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        [PreserveSig] int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
            [MarshalAs(UnmanagedType.LPWStr)] string arguments, int options, out uint processId);
    }

    [ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")]
    private class ApplicationActivationManager;

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetKnownFolderItem(in Guid folder, uint flags, nint token, in Guid id,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem? item);
}
