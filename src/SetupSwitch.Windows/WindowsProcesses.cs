using System.Collections.Immutable;
using System.ComponentModel;
using SetupSwitch.Core;

namespace SetupSwitch.Windows;

public sealed class WindowsProcesses(IProcessAccess access) : IProcesses
{
    public WindowsProcesses() : this(new NativeProcessAccess()) { }

    public Task<ProcessScan> ScanAsync(CancellationToken cancellationToken) => Task.Run(() =>
    {
        var targets = ImmutableArray.CreateBuilder<ProcessTarget>();
        var issues = ImmutableArray.CreateBuilder<OperationResult>();
        IReadOnlyList<int> ids;
        try { ids = access.EnumerateProcessIds(); }
        catch (Exception ex) when (NativeErrors.IsExpected(ex))
        {
            return new ProcessScan([], false, [NativeErrors.Result("Scan processes", "Processes", ex)]);
        }
        foreach (var pid in ids)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (pid <= 4 || pid == access.CurrentPid) continue;
            try
            {
                // This preliminary filter never grants eligibility; recheck on the opened handle.
                if (access.ReadSessionId(pid) != access.CurrentSessionId) continue;
                using var handle = access.Open(pid, false);
                if (handle.HasExited) continue;
                var details = handle.ReadDetails();
                if (!Eligible(details)) continue;
                var path = ConfigurationValidator.NormalizeLocalPath(details.ExecutablePath, true);
                if (path is null) throw new Win32Exception(13);
                targets.Add(new(details.Identity, path));
            }
            catch (ProcessGoneException) { /* Process exited before open. */ }
            catch (Exception ex) when (NativeErrors.IsExpected(ex))
            {
                issues.Add(NativeErrors.Result("Inspect process", $"PID {pid}", ex));
            }
        }
        return new ProcessScan(targets.ToImmutable(), issues.Count == 0, issues.ToImmutable());
    }, cancellationToken);

    public Task<PriorityReadResult> ReadPriorityAsync(ProcessTarget target, CancellationToken cancellationToken) => Task.Run(() =>
    {
        try
        {
            using var handle = access.Open(target.Identity.Pid, false);
            var failure = Verify(handle, target, "Read priority");
            if (failure is not null) return new PriorityReadResult(null, failure);
            return new PriorityReadResult(handle.ReadPriority(), Success("Read priority", target, "Priority captured."));
        }
        catch (Exception ex) when (NativeErrors.IsExpected(ex)) { return new PriorityReadResult(null, NativeErrors.Result("Read priority", target.ExecutablePath, ex)); }
    }, cancellationToken);

    public Task<PriorityChangeResult> SetPriorityAsync(ProcessTarget target, ProcessPriority priority,
        CancellationToken cancellationToken) => Task.Run(() =>
    {
        ProcessPriority? previous = null;
        var attempted = false;
        try
        {
            if (!Enum.IsDefined(priority)) return new PriorityChangeResult(null, false, Warning("Set priority", target, "Unsupported priority."));
            using var handle = access.Open(target.Identity.Pid, true);
            var failure = Verify(handle, target, "Set priority");
            if (failure is not null) return new PriorityChangeResult(null, false, failure);
            previous = handle.ReadPriority();
            if (previous == priority) return new PriorityChangeResult(previous, false,
                new(OperationOutcome.Skipped, "Set priority", target.ExecutablePath, "Priority already matches."));
            cancellationToken.ThrowIfCancellationRequested();
            attempted = true;
            handle.SetPriority(priority);
            return new PriorityChangeResult(previous, true, Success("Set priority", target, "Priority applied."));
        }
        catch (Exception ex) when (NativeErrors.IsExpected(ex))
        {
            return new PriorityChangeResult(previous, attempted, NativeErrors.Result("Set priority", target.ExecutablePath, ex));
        }
    }, cancellationToken);

    public Task<OperationResult> RequestCloseAsync(ProcessTarget target, Func<bool> closingAllowed, CancellationToken cancellationToken) => Task.Run(() =>
    {
        try
        {
            using var handle = access.Open(target.Identity.Pid, false);
            var failure = Verify(handle, target, "Close");
            if (failure is not null) return failure;
            cancellationToken.ThrowIfCancellationRequested();
            if (!closingAllowed()) return new OperationResult(OperationOutcome.Skipped, "Close", target.ExecutablePath, "Closing is disabled.");
            return handle.RequestMainWindowClose()
                ? Success("Close", target, "Close request sent; exit not yet confirmed.")
                : Warning("Close", target, "No usable main window, ambiguous windows, or request refused.");
        }
        catch (Exception ex) when (NativeErrors.IsExpected(ex)) { return NativeErrors.Result("Close", target.ExecutablePath, ex); }
    }, cancellationToken);

    public Task<ProcessStateResult> GetStateAsync(ProcessTarget target, CancellationToken cancellationToken) => Task.Run(() =>
    {
        try
        {
            using var handle = access.Open(target.Identity.Pid, false);
            if (handle.HasExited) return new ProcessStateResult(ProcessState.Exited, Success("Observe", target, "Process exited."));
            var details = handle.ReadDetails();
            if (details.Identity != target.Identity) return new ProcessStateResult(ProcessState.IdentityMismatch,
                Warning("Observe", target, "PID belongs to a different process; original identity is gone."));
            if (VerifyDetails(details, target) is false) return new ProcessStateResult(ProcessState.Unavailable,
                Warning("Observe", target, "Eligibility or path cannot be verified."));
            return new ProcessStateResult(ProcessState.Running, Success("Observe", target, "Process is still running."));
        }
        catch (ProcessGoneException)
        {
            return new ProcessStateResult(ProcessState.Exited, Success("Observe", target, "Process no longer exists."));
        }
        catch (Exception ex) when (NativeErrors.IsExpected(ex))
        {
            return new ProcessStateResult(ProcessState.Unavailable, NativeErrors.Result("Observe", target.ExecutablePath, ex));
        }
    }, cancellationToken);

    private bool Eligible(ProcessDetails details) => details.Identity.Pid > 4 &&
        details.Identity.Pid != access.CurrentPid && details.Identity.CreationTime > 0 &&
        details.UserSid == access.CurrentUserSid && details.SessionId == access.CurrentSessionId && !details.IsCritical && !details.IsSystemProcess;

    private bool VerifyDetails(ProcessDetails details, ProcessTarget target) => Eligible(details) &&
        details.Identity == target.Identity &&
        ConfigurationValidator.NormalizeLocalPath(target.ExecutablePath, true) is { } expected &&
        string.Equals(ConfigurationValidator.NormalizeLocalPath(details.ExecutablePath, true), expected, StringComparison.OrdinalIgnoreCase);

    private OperationResult? Verify(IProcessHandle handle, ProcessTarget target, string action) =>
        handle.HasExited || !VerifyDetails(handle.ReadDetails(), target)
            ? Warning(action, target, "Process exited, identity changed, or eligibility/path could not be verified.") : null;

    private static OperationResult Warning(string action, ProcessTarget target, string reason) => new(OperationOutcome.Warning, action, target.ExecutablePath, reason);
    private static OperationResult Success(string action, ProcessTarget target, string reason) => new(OperationOutcome.Succeeded, action, target.ExecutablePath, reason);
}
