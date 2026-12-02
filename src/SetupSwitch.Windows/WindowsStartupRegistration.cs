using System.Security;
using Microsoft.Win32;
using SetupSwitch.Core;

namespace SetupSwitch.Windows;

// Test boundary for one fixed HKCU value, not a general registry abstraction.
public interface IStartupEntry
{
    string? Read();
    void Write(string? value);
}

public sealed class WindowsStartupRegistration : IStartupRegistration
{
    private readonly string? executable;
    private readonly IStartupEntry entry;
    private readonly Func<string, bool> exists;
    public WindowsStartupRegistration(string? executable, IStartupEntry? entry = null, Func<string, bool>? exists = null)
    {
        this.executable = executable;
        this.entry = entry ?? new CurrentUserStartupEntry();
        this.exists = exists ?? File.Exists;
    }
    public static string? CommandFor(string? path)
    {
        var normalized = ConfigurationValidator.NormalizeLocalPath(path, true);
        if (normalized is null || !normalized.EndsWith("\\SetupSwitch.App.exe", StringComparison.OrdinalIgnoreCase)) return null;
        var command = $"\"{normalized}\" --startup";
        return command.Length <= 260 ? command : null;
    }
    private static bool IsOwned(string value)
    {
        const string suffix = "\" --startup";
        return value.StartsWith('"') && value.EndsWith(suffix, StringComparison.Ordinal) &&
            CommandFor(value[1..^suffix.Length]) is { } canonical &&
            string.Equals(canonical, value, StringComparison.OrdinalIgnoreCase);
    }
    private bool CanEnable => CommandFor(executable) is not null && exists(executable!);

    public Task<StartupRegistrationState> ReadAsync(CancellationToken cancellationToken) => Task.Run(() =>
    {
        try
        {
            var value = entry.Read();
            var available = CanEnable;
            var registered = value is not null && IsOwned(value);
            var matches = registered && available && string.Equals(value, CommandFor(executable), StringComparison.OrdinalIgnoreCase);
            var detail = value is not null && !registered ? "The SetupSwitch startup value contains an unrecognized command; it will not be overwritten or removed." :
                !available ? "Startup requires an available SetupSwitch.App.exe at a stable local path (maximum startup command length: 260 characters). Launch that executable instead of dotnet to enable it." :
                registered && !matches ? "Startup points to a different or moved executable. Save settings to repair the path." :
                matches ? "Windows startup is registered for this executable." : "Windows startup is not registered.";
            return new StartupRegistrationState(available && (value is null || registered), registered, matches, detail);
        }
        catch (Exception ex) when (Expected(ex))
        { return new StartupRegistrationState(false, false, false, $"Startup registration could not be read ({ex.GetType().Name})."); }
    }, cancellationToken);

    public Task<OperationResult> SetEnabledAsync(bool enabled, CancellationToken cancellationToken) => Task.Run(() =>
    {
        try
        {
            var before = entry.Read();
            if (before is not null && !IsOwned(before)) return Result(OperationOutcome.Warning, "Unrecognized startup value preserved. Resolve it before changing startup.");
            if (enabled && !CanEnable) return Result(OperationOutcome.Warning, "The startup executable is unavailable or unsupported. Launch the installed SetupSwitch.App.exe and retry.");
            var desired = enabled ? CommandFor(executable) : null;
            if (string.Equals(before, desired, StringComparison.OrdinalIgnoreCase)) return Result(OperationOutcome.Skipped, "Startup registration already matches.");
            cancellationToken.ThrowIfCancellationRequested();
            // Recheck before writing; never knowingly overwrite an external edit.
            if (!string.Equals(entry.Read(), before, StringComparison.Ordinal)) return Result(OperationOutcome.Warning, "Startup registration changed externally. Review it and retry.");
            entry.Write(desired);
            return Result(OperationOutcome.Succeeded, enabled ? "Windows startup enabled." : "Windows startup disabled.");
        }
        catch (Exception ex) when (Expected(ex))
        { return Result(OperationOutcome.Warning, $"Startup registration could not be changed ({ex.GetType().Name}). Save settings again to retry."); }
    }, cancellationToken);

    private static OperationResult Result(OperationOutcome outcome, string detail) => new(outcome, "Startup registration", "SetupSwitch", detail);
    private static bool Expected(Exception ex) => ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException;

    private sealed class CurrentUserStartupEntry : IStartupEntry
    {
        private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string Name = "SetupSwitch";
        public string? Read()
        {
            using var key = Registry.CurrentUser.OpenSubKey(Key, false);
            var value = key?.GetValue(Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (value is not null && (value is not string || key!.GetValueKind(Name) != RegistryValueKind.String))
                throw new IOException("Unrecognized startup value type.");
            return (string?)value;
        }
        public void Write(string? value)
        {
            if (value is null)
            {
                using var key = Registry.CurrentUser.OpenSubKey(Key, true);
                key?.DeleteValue(Name, false);
            }
            else
            {
                using var key = Registry.CurrentUser.CreateSubKey(Key, true);
                key.SetValue(Name, value, RegistryValueKind.String);
            }
        }
    }
}
