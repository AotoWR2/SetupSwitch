using System.Collections.Immutable;

namespace SetupSwitch.Core;

public sealed record PowerPlan(Guid Id, string Name);
public sealed record PowerPlanListResult(ImmutableArray<PowerPlan> Plans, OperationResult Result);
public sealed record ProcessTarget(ProcessIdentity Identity, string ExecutablePath);
public sealed record ProcessScan(ImmutableArray<ProcessTarget> Processes, bool IsComplete,
    ImmutableArray<OperationResult> Issues);
public enum ProcessState { Running, Exited, IdentityMismatch, Unavailable }
public sealed record ProcessStateResult(ProcessState State, OperationResult Result);
public sealed record PriorityReadResult(ProcessPriority? Priority, OperationResult Result);
// Baseline is captured on the mutation handle before writing, including uncertain failed writes.
public sealed record PriorityChangeResult(ProcessPriority? PreviousPriority, bool MayHaveChanged, OperationResult Result);

public interface IProcesses
{
    Task<ProcessScan> ScanAsync(CancellationToken cancellationToken);
    Task<PriorityReadResult> ReadPriorityAsync(ProcessTarget target, CancellationToken cancellationToken);
    Task<PriorityChangeResult> SetPriorityAsync(ProcessTarget target, ProcessPriority priority, CancellationToken cancellationToken);
    Task<OperationResult> RequestCloseAsync(ProcessTarget target, Func<bool> closingAllowed, CancellationToken cancellationToken);
    Task<ProcessStateResult> GetStateAsync(ProcessTarget target, CancellationToken cancellationToken);
}

public interface IApplicationLauncher
{
    Task<OperationResult> LaunchAsync(ApplicationRule rule, CancellationToken cancellationToken);
}

public sealed record ApplicationCandidate(string Name, string? ExecutablePath, string Arguments,
    string? WorkingDirectory, OperationResult Result);
public sealed record ApplicationDiscoveryResult(ImmutableArray<ApplicationCandidate> Applications,
    ImmutableArray<OperationResult> Issues);

public interface IApplicationDiscovery
{
    Task<ApplicationDiscoveryResult> RunningAsync(CancellationToken cancellationToken);
    Task<ApplicationDiscoveryResult> InstalledAsync(CancellationToken cancellationToken);
    Task<ApplicationCandidate> SelectFileAsync(string path, CancellationToken cancellationToken);
}
