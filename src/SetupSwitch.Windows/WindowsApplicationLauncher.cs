using System.Diagnostics;
using SetupSwitch.Core;

namespace SetupSwitch.Windows;

public interface IExecutableLaunchAccess
{
    bool FileExists(string path);
    bool DirectoryExists(string path);
    void Start(string executablePath, string arguments, string workingDirectory);
    Task<OperationResult> StartOnDisplayAsync(string executablePath, string arguments, string workingDirectory, string displayPath, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Start(executablePath, arguments, workingDirectory);
        return Task.FromResult(new OperationResult(OperationOutcome.Warning, "Launch", executablePath, "Process started; screen placement is unavailable."));
    }
}

public sealed class WindowsApplicationLauncher(IProcesses processes, IExecutableLaunchAccess access) : IApplicationLauncher
{
    public WindowsApplicationLauncher(IProcesses processes) : this(processes, new NativeExecutableLaunchAccess()) { }

    public async Task<OperationResult> LaunchAsync(ApplicationRule rule, CancellationToken cancellationToken)
    {
        var profile = Profile.Create("Launch validation") with { Rules = [rule] };
        if (!ConfigurationValidator.Validate(Configuration.Empty with { Profiles = [profile] }).IsValid)
            return new(OperationOutcome.Failed, "Launch", "Application", "Invalid application rule.");
        if (rule.Action != ActivationAction.Launch)
            return new(OperationOutcome.Skipped, "Launch", rule.ExecutablePath, "Rule does not request launching.");
        var path = ConfigurationValidator.NormalizeLocalPath(rule.ExecutablePath, true)!;
        if (WindowsTargetPolicy.IsSystemPath(path))
            return new(OperationOutcome.Warning, "Launch", path, "Windows-directory executables are excluded from application management.");
        var scan = await processes.ScanAsync(cancellationToken).ConfigureAwait(false);
        if (scan.Processes.Any(p => string.Equals(p.ExecutablePath, path, StringComparison.OrdinalIgnoreCase)))
            return new(OperationOutcome.Skipped, "Launch", path, "An exact-path process is already running.");
        if (!scan.IsComplete)
            return new(OperationOutcome.Warning, "Launch", path, "Duplicate check was incomplete; launch skipped.");
        return await Task.Run(async () =>
        {
            try
            {
                var workingDirectory = rule.WorkingDirectory is null
                    ? Path.GetDirectoryName(path)!
                    : ConfigurationValidator.NormalizeLocalPath(rule.WorkingDirectory, false)!;
                if (!access.FileExists(path) || !access.DirectoryExists(workingDirectory))
                    return new OperationResult(OperationOutcome.Warning, "Launch", path, "Executable or working directory is unavailable.");
                cancellationToken.ThrowIfCancellationRequested();
                if (rule.TargetDisplayPath is { } displayPath)
                    return await access.StartOnDisplayAsync(path, rule.Arguments, workingDirectory, displayPath, cancellationToken).ConfigureAwait(false);
                access.Start(path, rule.Arguments, workingDirectory);
                return new OperationResult(OperationOutcome.Succeeded, "Launch", path, "Process started; application readiness is not guaranteed.");
            }
            catch (Exception ex) when (NativeErrors.IsExpected(ex)) { return NativeErrors.Result("Launch", path, ex); }
        }, cancellationToken).ConfigureAwait(false);
    }
}

internal sealed class NativeExecutableLaunchAccess : IExecutableLaunchAccess
{
    public bool FileExists(string path) => File.Exists(path);
    public bool DirectoryExists(string path) => Directory.Exists(path);
    public Task<OperationResult> StartOnDisplayAsync(string executablePath, string arguments, string workingDirectory, string displayPath, CancellationToken token) =>
        WindowLaunchPlacement.StartAsync(executablePath, arguments, workingDirectory, displayPath, token);
    public void Start(string executablePath, string arguments, string workingDirectory)
    {
        // Arguments is the literal Windows command-line tail for this exact executable.
        // No shell, environment expansion, inferred executable, or runas verb.
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = executablePath,
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false
        });
        if (process is null) throw new IOException("Process creation did not return a handle.");
    }
}
