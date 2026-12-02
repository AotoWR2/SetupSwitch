namespace SetupSwitch.Windows;

internal static class WindowsTargetPolicy
{
    // Conservative exclusion: Windows components are not application-management targets.
    // This also excludes utilities such as the system copy of Notepad.
    internal static bool IsSystemPath(string path)
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";
        return root.Length > 1 && path.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }
}
