using Microsoft.Win32;

namespace TinyExplorer;

// "폴더를 TinyExplorer로 열기": makes TinyExplorer the default verb of folders and drives for this user, so
// double-clicking a folder, a shortcut to one or a drive opens it here (in the running instance, through --add).
// Only HKCU\Software\Classes\Directory and Drive change; the shell's virtual folders (Control Panel, Recycle Bin)
// are Folder items and keep opening in Windows Explorer.
internal static class FolderOpenRegistration
{
    private const string Verb = "TinyExplorer";
    // The default verb the class had before, given back when the option is turned off.
    private const string PreviousDefaultValue = "PreviousDefault";
    private static readonly string[] Classes = ["Directory", "Drive"];

    // Moved aside by the tests, so they do not change how this PC opens folders.
    internal static string ClassesRoot { get; set; } = @"Software\Classes";

    internal static bool IsEnabled()
    {
        using RegistryKey? shell = Registry.CurrentUser.OpenSubKey($@"{ClassesRoot}\Directory\shell");
        return shell?.GetValue("") is Verb;
    }

    internal static void SetEnabled(bool enabled)
    {
        foreach (string type in Classes)
        {
            if (enabled)
                Register(type);
            else
                Unregister(type);
        }
    }

    // A copy that was moved, or an update that installed elsewhere, points the verb at the program now running.
    internal static void UpdateCommand()
    {
        if (!IsEnabled())
            return;
        foreach (string type in Classes)
        {
            using RegistryKey? command = Registry.CurrentUser.OpenSubKey($@"{ClassesRoot}\{type}\shell\{Verb}\command");
            if (command?.GetValue("") as string != Command)
                Register(type);
        }
    }

    // The path "%1" is quoted; a drive's "C:\" then ends in \", which --add reads back as the drive root.
    private static string Command => $"\"{ProgramPath}\" --add \"%1\"";

    // A packaged copy is started through its execution alias, whose path stays the same across updates.
    private static string ProgramPath => ExplorerUpdate.IsPackaged
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "WindowsApps", "TinyExplorer.exe")
        : Environment.ProcessPath ?? Application.ExecutablePath;

    private static void Register(string type)
    {
        using RegistryKey shell = Registry.CurrentUser.CreateSubKey($@"{ClassesRoot}\{type}\shell")
            ?? throw new IOException("폴더 열기 레지스트리를 열 수 없습니다.");
        using RegistryKey verb = shell.CreateSubKey(Verb);
        if (shell.GetValue("") is string previous && previous != Verb)
            verb.SetValue(PreviousDefaultValue, previous);
        verb.SetValue("", "TinyExplorer로 열기");
        verb.SetValue("Icon", $"\"{ProgramPath}\",0");
        using (RegistryKey command = verb.CreateSubKey("command"))
            command.SetValue("", Command);
        shell.SetValue("", Verb);
    }

    private static void Unregister(string type)
    {
        using RegistryKey? shell = Registry.CurrentUser.OpenSubKey($@"{ClassesRoot}\{type}\shell", writable: true);
        if (shell is null)
            return;
        string? previous;
        using (RegistryKey? verb = shell.OpenSubKey(Verb))
            previous = verb?.GetValue(PreviousDefaultValue) as string;
        // Another program may have taken the default since; then it stays.
        if (shell.GetValue("") is Verb)
        {
            if (previous is not null)
                shell.SetValue("", previous);
            else
                shell.DeleteValue("", throwOnMissingValue: false);
        }
        shell.DeleteSubKeyTree(Verb, throwOnMissingSubKey: false);
    }
}
