using System.Runtime.InteropServices;
using SetupSwitch.Core;

namespace SetupSwitch.Windows;

/// <summary>Call on the thread that owns the supplied window.</summary>
public sealed class WindowsHotkeyRegistration(nint window) : IHotkeyRegistration
{
    public static (uint Modifiers, uint Key)? Parse(string text)
    {
        var normalized = ConfigurationValidator.NormalizeHotkey(text);
        if (normalized is null) return null;
        var parts = normalized.Split('+');
        uint modifiers = 0x4000; // MOD_NOREPEAT; no keyboard hook.
        foreach (var part in parts[..^1]) modifiers |= part switch { "ALT" => 1u, "CTRL" => 2u, "SHIFT" => 4u, _ => 0u };
        var key = parts[^1];
        uint vk = key.Length == 1 ? key[0] : 0x70u + uint.Parse(key[1..], System.Globalization.CultureInfo.InvariantCulture) - 1;
        return (modifiers, vk);
    }
    public OperationResult Register(int id, string hotkey)
    {
        var keys = Parse(hotkey);
        if (window == 0 || id is < 1 or > 0xBFFF || keys is null)
            return new(OperationOutcome.Failed, "Register shortcut", hotkey, "Invalid shortcut or unavailable window.");
        return Native.RegisterHotKey(window, id, keys.Value.Modifiers, keys.Value.Key)
            ? new(OperationOutcome.Succeeded, "Register shortcut", hotkey, "Shortcut registered.")
            : new(OperationOutcome.Warning, "Register shortcut", hotkey,
                $"Shortcut is unavailable or already registered by another application (Windows error {Marshal.GetLastWin32Error()}). Choose another combination.");
    }
    public OperationResult Unregister(int id) => Native.UnregisterHotKey(window, id)
        ? new(OperationOutcome.Succeeded, "Unregister shortcut", "Shortcut", "Shortcut released.")
        : new(OperationOutcome.Warning, "Unregister shortcut", "Shortcut", $"Windows could not release the shortcut (error {Marshal.GetLastWin32Error()}).");

    private static class Native
    {
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool UnregisterHotKey(nint window, int id);
    }
}
