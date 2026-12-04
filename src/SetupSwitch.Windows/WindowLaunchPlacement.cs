using System.Diagnostics;
using System.Runtime.InteropServices;
using SetupSwitch.Core;

namespace SetupSwitch.Windows;

// Only the process returned by this launch is eligible. Never follow child processes,
// infer an executable from a window title, activate a window, or alter display settings.
internal static class WindowLaunchPlacement
{
    public static async Task<OperationResult> StartAsync(string path, string arguments, string directory,
        string displayPath, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(new ProcessStartInfo(path, arguments)
        { WorkingDirectory = directory, UseShellExecute = false });
        if (process is null) throw new IOException("Process creation did not return a handle.");
        // Retain the launch handle, rather than reopening a potentially recycled PID.
        var handle = process.SafeHandle;
        var pid = process.Id;
        OperationResult Warning(string reason) => new(OperationOutcome.Warning, "Launch", path, "Process started; " + reason);
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(5))
        {
            token.ThrowIfCancellationRequested();
            if (process.HasExited) return Warning("launcher exited before a unique window appeared. Child windows were not moved.");
            var windows = new List<nint>();
            if (!EnumWindows((window, _) =>
                {
                    GetWindowThreadProcessId(window, out var owner);
                    if (owner == pid && IsWindowVisible(window) && GetWindow(window, 4) == 0) windows.Add(window);
                    return true;
                }, 0)) return Warning("window enumeration failed.");
            if (windows.Count > 1) return Warning("multiple visible windows are ambiguous; screen placement skipped.");
            if (windows.Count == 1)
            {
                var window = windows[0];
                if (IsIconic(window) || IsZoomed(window) || (GetWindowLong(window, -16) & 0x00C00000) == 0)
                    return Warning("minimized, maximized or borderless/fullscreen window left unchanged.");
                var work = FindWorkArea(displayPath);
                if (work is null) return Warning("selected screen is disconnected or ambiguous; default placement retained.");
                if (!GetWindowRect(window, out var rect)) return Warning("window bounds are unavailable.");
                var area = work.Value;
                var x = area.Left + Math.Max(0, (area.Right - area.Left - (rect.Right - rect.Left)) / 2);
                var y = area.Top + Math.Max(0, (area.Bottom - area.Top - (rect.Bottom - rect.Top)) / 2);
                GetWindowThreadProcessId(window, out var owner);
                if (process.HasExited || handle.IsClosed || owner != pid || !IsWindowVisible(window) || GetWindow(window, 4) != 0)
                    return Warning("window identity changed before placement.");
                // ASYNCWINDOWPOS avoids waiting on another application's message thread.
                // NOSIZE, NOZORDER and NOACTIVATE retain size, stacking and keyboard focus.
                if (!SetWindowPos(window, 0, x, y, 0, 0, 0x4000 | 0x0001 | 0x0004 | 0x0010))
                    return Warning("Windows refused screen placement.");
                for (var attempt = 0; attempt < 5; attempt++)
                {
                    await Task.Delay(100, token).ConfigureAwait(false);
                    GetWindowThreadProcessId(window, out owner);
                    if (process.HasExited || owner != pid) break;
                    if (GetWindowRect(window, out var placed) && placed.Left == x && placed.Top == y)
                        return new(OperationOutcome.Succeeded, "Launch", path, "Process started and initial screen placement verified. The application may move itself later.");
                }
                return Warning("screen placement requested once; the application may override it.");
            }
            await Task.Delay(100, token).ConfigureAwait(false);
        }
        return Warning("no unique visible window appeared within five seconds; screen placement skipped.");
    }

    private static Rect? FindWorkArea(string identity)
    {
        var sources = new List<string>();
        for (uint i = 0; i < 128; i++)
        {
            var adapter = Device.Create();
            if (!EnumDisplayDevices(null, i, ref adapter, 0)) break;
            if ((adapter.State & 1) == 0) continue;
            for (uint j = 0; j < 128; j++)
            {
                var monitor = Device.Create();
                if (!EnumDisplayDevices(adapter.Name, j, ref monitor, 1)) break;
                if ((monitor.State & 1) != 0 && string.Equals(monitor.Id, identity, StringComparison.OrdinalIgnoreCase))
                    sources.Add(adapter.Name);
            }
        }
        if (sources.Count != 1) return null;
        var areas = new List<Rect>();
        if (!EnumDisplayMonitors(0, 0, (nint monitor, nint dc, ref Rect rect, nint data) =>
            {
                var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>(), Name = "" };
                if (GetMonitorInfo(monitor, ref info) && string.Equals(info.Name, sources[0], StringComparison.OrdinalIgnoreCase))
                    areas.Add(info.Work);
                return true;
            }, 0)) return null;
        return areas.Count == 1 && areas[0].Right > areas[0].Left && areas[0].Bottom > areas[0].Top ? areas[0] : null;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct Device
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint State;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
        public static Device Create() => new() { Size = Marshal.SizeOf<Device>(), Name = "", Description = "", Id = "", Key = "" };
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct MonitorInfo
    {
        public int Size; public Rect Monitor, Work; public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
    }
    private delegate bool WindowCallback(nint window, nint data);
    private delegate bool MonitorCallback(nint monitor, nint dc, ref Rect rect, nint data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, nint data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern bool IsZoomed(nint window);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint window, int index);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplayDevices(string? name, uint index, ref Device device, uint flags);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorCallback callback, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
}
