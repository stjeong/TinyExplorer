using Microsoft.Win32;

namespace TinyExplorer;

internal static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "TinyExplorer";

    internal static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) is string { Length: > 0 };
    }

    internal static void SetEnabled(bool enabled)
    {
        if (!enabled)
        {
            using var existing = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            existing?.DeleteValue(ValueName, throwOnMissingValue: false);
            return;
        }

        // Use the stable package app ID so a package update does not invalidate the Run entry.
        string command = ExplorerUpdate.IsPackaged
            ? $"\"{Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")}\" shell:AppsFolder\\{ExplorerUpdate.GetPackageAppId()}"
            : $"\"{Application.ExecutablePath}\"";
        using var key = Registry.CurrentUser.CreateSubKey(RunKey)
            ?? throw new IOException("Windows 시작 프로그램 레지스트리를 열 수 없습니다.");
        key.SetValue(ValueName, command, RegistryValueKind.String);
    }
}
