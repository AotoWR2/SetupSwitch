using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Microsoft.Win32;
using SetupSwitch.Core;

namespace SetupSwitch.Windows;

public sealed class WindowsApplicationDiscovery(IProcesses processes) : IApplicationDiscovery
{
    public async Task<ApplicationDiscoveryResult> RunningAsync(CancellationToken cancellationToken)
    {
        var scan = await processes.ScanAsync(cancellationToken).ConfigureAwait(false);
        return new(scan.Processes.DistinctBy(p => p.ExecutablePath, StringComparer.OrdinalIgnoreCase)
            .Select(p => Candidate(Path.GetFileNameWithoutExtension(p.ExecutablePath), p.ExecutablePath, "", null))
            .ToImmutableArray(), scan.Issues);
    }

    public Task<ApplicationCandidate> SelectFileAsync(string path, CancellationToken cancellationToken) =>
        Task.Run(() => ReadFile(path), cancellationToken);

    public Task<ApplicationDiscoveryResult> InstalledAsync(CancellationToken cancellationToken) => Task.Run(() =>
    {
        var applications = ImmutableArray.CreateBuilder<ApplicationCandidate>();
        var issues = ImmutableArray.CreateBuilder<OperationResult>();
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var paths = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths");
                if (paths is null) continue;
                var names = paths.GetSubKeyNames();
                if (names.Length > 4096) issues.Add(new(OperationOutcome.Warning, "Read App Paths", hive.ToString(), "Application discovery limit reached."));
                foreach (var name in names.Take(4096))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        using var entry = paths.OpenSubKey(name);
                        var raw = entry?.GetValue(null, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                        applications.Add(Candidate(name, Unquote(raw), "", null));
                    }
                    catch (Exception ex) when (NativeErrors.IsExpected(ex)) { issues.Add(NativeErrors.Result("Discover application", name, ex)); }
                }
            }
            catch (Exception ex) when (NativeErrors.IsExpected(ex)) { issues.Add(NativeErrors.Result("Read App Paths", hive.ToString(), ex)); }
        }
        foreach (var folder in new[] { Environment.SpecialFolder.StartMenu, Environment.SpecialFolder.CommonStartMenu })
        {
            var root = Environment.GetFolderPath(folder);
            if (string.IsNullOrEmpty(root)) continue;
            try
            {
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = true, IgnoreInaccessible = false,
                    AttributesToSkip = FileAttributes.ReparsePoint, MaxRecursionDepth = 8
                };
                var count = 0;
                foreach (var link in Directory.EnumerateFiles(root, "*.lnk", options))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (++count > 4096)
                    {
                        issues.Add(new(OperationOutcome.Warning, "Discover shortcuts", root, "Shortcut discovery limit reached."));
                        break;
                    }
                    applications.Add(ReadFile(link));
                }
            }
            catch (Exception ex) when (NativeErrors.IsExpected(ex)) { issues.Add(NativeErrors.Result("Discover shortcuts", root, ex)); }
        }
        return new ApplicationDiscoveryResult(applications
            .DistinctBy(a => (a.ExecutablePath?.ToUpperInvariant(), a.Arguments, a.Name)).ToImmutableArray(), issues.ToImmutable());
    }, cancellationToken);

    private static ApplicationCandidate ReadFile(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        try
        {
            if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                // Only local shortcut files. Do not resolve, search, update, or execute the link.
                if (ConfigurationValidator.NormalizeLocalPath(path, false) is null || !File.Exists(path))
                    return Unsupported(name, "Shortcut is not an available local file.");
                var link = (IShellLinkW)new ShellLink();
                try
                {
                    ((IPersistFile)link).Load(path, 0);
                    var target = new StringBuilder(32768);
                    // Read beyond schema limits so truncation cannot silently make oversized data valid.
                    var arguments = new StringBuilder(32768);
                    var directory = new StringBuilder(32768);
                    link.GetPath(target, target.Capacity, 0, 4); // SLGP_RAWPATH; never Resolve.
                    link.GetArguments(arguments, arguments.Capacity);
                    link.GetWorkingDirectory(directory, directory.Capacity);
                    return Candidate(name, target.ToString(), arguments.ToString(), directory.Length == 0 ? null : directory.ToString());
                }
                finally { Marshal.FinalReleaseComObject(link); }
            }
            return Candidate(name, path, "", null);
        }
        catch (COMException ex) { return Unsupported(name, $"Shortcut could not be read (HRESULT 0x{ex.HResult:X8})."); }
        catch (Exception ex) when (NativeErrors.IsExpected(ex)) { return new(name, null, "", null, NativeErrors.Result("Select application", name, ex)); }
    }

    private static string? Unquote(string? path) => path is { Length: >= 2 } && path[0] == '"' && path[^1] == '"' ? path[1..^1] : path;

    private static ApplicationCandidate Candidate(string name, string? path, string arguments, string? directory)
    {
        var normalized = ConfigurationValidator.NormalizeLocalPath(path, true);
        if (normalized is null) return Unsupported(name, "No supported local executable target. Packaged, shell and indirect targets are not inferred.");
        if (WindowsTargetPolicy.IsSystemPath(normalized))
            return Unsupported(name, "Windows-directory executables are excluded from application management.");
        var rule = new ApplicationRule(normalized, ActivationAction.None, arguments, directory);
        if (!ConfigurationValidator.Validate(Configuration.Empty with { Profiles = [Profile.Create("Candidate") with { Rules = [rule] }] }).IsValid)
            return Unsupported(name, "Application data exceeds validation bounds or has an invalid working directory.");
        var available = File.Exists(normalized) && (directory is null || Directory.Exists(directory));
        return new(name, normalized, arguments, directory, new(available ? OperationOutcome.Succeeded : OperationOutcome.Warning,
            "Discover application", normalized, available ? "Desktop executable found." : "Executable or working directory is unavailable; repair before activation."));
    }

    private static ApplicationCandidate Unsupported(string name, string reason) =>
        new(name, null, "", null, new(OperationOutcome.Warning, "Discover application", name, reason));

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int length, nint findData, uint flags);
        void GetIDList(out nint list);
        void SetIDList(nint list);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder description, int length);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string description);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder directory, int length);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string directory);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder arguments, int length);
    }
}
