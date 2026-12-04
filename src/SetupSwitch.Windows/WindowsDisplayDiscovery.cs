using System.Collections.Immutable;
using System.Runtime.InteropServices;
using SetupSwitch.Core;

namespace SetupSwitch.Windows;

// Read-only CCD APIs. No display configuration setters, WMI dependency or elevation.
public sealed class WindowsDisplayDiscovery : IDisplayDiscovery
{
    private const uint ActivePaths = 2;
    private const int InsufficientBuffer = 122;

    public Task<DisplaySnapshot> ReadAsync(CancellationToken cancellationToken) =>
        Task.Run(() => Read(cancellationToken), cancellationToken);

    private static DisplaySnapshot Read(CancellationToken token)
    {
        // A switch can change topology between sizing and querying. Retry only three times.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            token.ThrowIfCancellationRequested();
            var error = GetDisplayConfigBufferSizes(ActivePaths, out var pathCount, out var modeCount);
            if (error != 0) return Failure(error);
            if (pathCount > 1024 || modeCount > 4096) return Failure(null, "Display enumeration exceeded safe bounds.");
            var paths = new PathInfo[Math.Max(1, pathCount)];
            var modes = new ModeInfo[Math.Max(1, modeCount)];
            error = QueryDisplayConfig(ActivePaths, ref pathCount, paths, ref modeCount, modes, 0);
            if (error == InsufficientBuffer) continue;
            if (error != 0) return Failure(error);
            var displays = ImmutableArray.CreateBuilder<ConnectedDisplay>();
            var identities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < pathCount; i++)
            {
                token.ThrowIfCancellationRequested();
                var target = paths[i].Target;
                if (target.Available == 0) return Failure(null, "An active display became unavailable. Retry discovery.");
                var name = new TargetName
                {
                    Header = new() { Type = 2, Size = (uint)Marshal.SizeOf<TargetName>(), Adapter = target.Adapter, Id = target.Id },
                    FriendlyName = "", DevicePath = ""
                };
                error = DisplayConfigGetDeviceInfo(ref name);
                if (error != 0) return Failure(error);
                if (string.IsNullOrWhiteSpace(name.DevicePath) || !identities.Add(name.DevicePath))
                    return Failure(null, "Display identity is missing or ambiguous. Automatic activation is unavailable.");
                displays.Add(new(name.DevicePath, string.IsNullOrWhiteSpace(name.FriendlyName) ? "Unnamed display" : name.FriendlyName));
            }
            return new(displays.ToImmutable(), new(OperationOutcome.Succeeded, "Display discovery", "Windows", "Active displays read."));
        }
        return Failure(null, "Display connections are changing. Retry after the connection settles.");
    }

    private static DisplaySnapshot Failure(int? error, string? reason = null) => new([], new(
        OperationOutcome.Warning, "Display discovery", "Windows", reason ?? $"Active displays could not be read (Windows error {error})."));

    // Native layouts from wingdi.h. Mode data is required by QueryDisplayConfig but is not interpreted.
    [StructLayout(LayoutKind.Sequential)] private struct Luid { public uint Low; public int High; }
    [StructLayout(LayoutKind.Sequential)] private struct SourceInfo
    { public Luid Adapter; public uint Id, ModeIndex, Status; }
    [StructLayout(LayoutKind.Sequential)] private struct TargetInfo
    {
        public Luid Adapter;
        public uint Id, ModeIndex, Technology, Rotation, Scaling, RefreshNumerator, RefreshDenominator, ScanLine;
        public int Available;
        public uint Status;
    }
    [StructLayout(LayoutKind.Sequential)] private struct PathInfo
    { public SourceInfo Source; public TargetInfo Target; public uint Flags; }
    [StructLayout(LayoutKind.Explicit, Size = 64)] private struct ModeInfo
    { [FieldOffset(0)] public uint Type; }
    [StructLayout(LayoutKind.Sequential)] private struct DeviceHeader
    { public uint Type, Size; public Luid Adapter; public uint Id; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct TargetName
    {
        public DeviceHeader Header;
        public uint Flags, Technology;
        public ushort Manufacturer, Product;
        public uint Connector;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string FriendlyName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DevicePath;
    }

    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint pathCount,
        [Out] PathInfo[] paths, ref uint modeCount, [Out] ModeInfo[] modes, nint topology);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int DisplayConfigGetDeviceInfo(ref TargetName name);
}
