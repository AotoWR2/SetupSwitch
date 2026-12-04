using System.Collections.Immutable;
using System.Diagnostics;

namespace SetupSwitch.Core;

public interface IOperationClock
{
    TimeSpan Elapsed { get; }
    Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken);
}

public sealed class OperationClock : IOperationClock
{
    private readonly long origin = Stopwatch.GetTimestamp();
    public TimeSpan Elapsed => Stopwatch.GetElapsedTime(origin);
    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) => Task.Delay(delay, cancellationToken);
}

// This is one explicit close stage, never a monitor. Lifecycle sequencing stays in Core.
public sealed class GracefulCloseStage(IProcesses processes, IOperationClock clock)
{
    public async Task<ImmutableArray<OperationResult>> ExecuteAsync(IEnumerable<string> executablePaths,
        bool profileAllowsClosing, Func<bool> globalVeto, CancellationToken cancellationToken)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in executablePaths)
        {
            var normalized = ConfigurationValidator.NormalizeLocalPath(path, true);
            if (normalized is null) return [new(OperationOutcome.Failed, "Close", "Profile", "Invalid executable path; no close requests sent.")];
            paths.Add(normalized);
        }
        bool Allowed() => profileAllowsClosing && !globalVeto();
        if (!Allowed()) return [new(OperationOutcome.Skipped, "Close", "Profile", "Closing is disabled.")];
        var deadline = clock.Elapsed + TimeSpan.FromSeconds(5);
        var scan = await processes.ScanAsync(cancellationToken).ConfigureAwait(false);
        var results = scan.Issues.ToBuilder();
        var pending = new List<ProcessTarget>();
        foreach (var target in scan.Processes.DistinctBy(p => p.Identity))
        {
            if (!paths.Contains(target.ExecutablePath)) continue;
            cancellationToken.ThrowIfCancellationRequested();
            if (clock.Elapsed >= deadline)
            {
                results.Add(new(OperationOutcome.Warning, "Close", target.ExecutablePath, "Close-stage deadline reached before request."));
                continue;
            }
            if (!Allowed())
            {
                results.Add(new(OperationOutcome.Skipped, "Close", target.ExecutablePath, "Closing was disabled before request."));
                continue;
            }
            var request = await processes.RequestCloseAsync(target, Allowed, cancellationToken).ConfigureAwait(false);
            if (request.Outcome == OperationOutcome.Succeeded) pending.Add(target);
            else results.Add(request);
        }
        while (pending.Count != 0 && clock.Elapsed < deadline)
        {
            foreach (var target in pending.ToArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (clock.Elapsed >= deadline) break;
                var state = await processes.GetStateAsync(target, cancellationToken).ConfigureAwait(false);
                if (state.State is ProcessState.Exited or ProcessState.IdentityMismatch)
                {
                    results.Add(new(OperationOutcome.Succeeded, "Close", target.ExecutablePath, "Original process exited."));
                    pending.Remove(target);
                }
                else if (state.State == ProcessState.Unavailable)
                {
                    results.Add(new(OperationOutcome.Warning, "Close", target.ExecutablePath, "Request sent; process exit could not be verified."));
                    pending.Remove(target);
                }
            }
            var remaining = deadline - clock.Elapsed;
            if (pending.Count != 0 && remaining > TimeSpan.Zero)
                await clock.DelayAsync(remaining < TimeSpan.FromMilliseconds(50) ? remaining : TimeSpan.FromMilliseconds(50), cancellationToken).ConfigureAwait(false);
        }
        foreach (var target in pending)
            results.Add(new(OperationOutcome.Warning, "Close", target.ExecutablePath, "Request sent; still running at the shared deadline. No further close request was sent."));
        // Multi-process applications can report the same outcome for many identities.
        // Keep different outcomes separate, but avoid presenting identical rows as retries.
        return results.Where(result => result.Action != "Close").Concat(
            results.Where(result => result.Action == "Close").GroupBy(result => result).Select(group => group.Count() > 1
            ? group.Key with { Reason = $"{group.Count()} matching processes: {group.Key.Reason} Each process was checked once during this activation." }
            : group.Key)).ToImmutableArray();
    }
}
