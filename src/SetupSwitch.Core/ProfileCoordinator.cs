using System.Collections.Immutable;

namespace SetupSwitch.Core;

/// <summary>One session owner. UI consumers read immutable snapshots and marshal presentation themselves.</summary>
public sealed class ProfileCoordinator : IAsyncDisposable
{
    private const int TrackingLimit = 10000;
    private readonly IPowerPlans power;
    private readonly IProcesses processes;
    private readonly IApplicationLauncher launcher;
    private readonly IOperationClock clock;
    private readonly GracefulCloseStage closer;
    private readonly SemaphoreSlim transitionGate = new(1, 1);
    private readonly object lifecycle = new();
    private readonly CancellationTokenSource stop = new();
    private readonly CancellationToken stopToken;
    private readonly Dictionary<ProcessIdentity, Restoration> restorations = [];
    private readonly Dictionary<ProcessIdentity, Attempt> attempts = [];
    private readonly Queue<OperationResult> results = new();
    private readonly HashSet<OperationResult> monitorWarnings = [];
    private Profile? active;
    private bool sessionCaptured;
    private Guid? baseline;
    private bool powerOwned;
    private bool powerRestorePending;
    private bool hasWarnings;
    private int closingVeto = 1;
    private int exitRequested;
    private long generation;
    private Task monitor = Task.CompletedTask;
    private CancellationTokenSource? monitorCancellation;
    private Task<TransitionResult>? exitTask;
    private CoordinatorSnapshot snapshot = new(CoordinatorStatus.Inactive, null, false, 0, false, false, []);

    public ProfileCoordinator(IPowerPlans power, IProcesses processes, IApplicationLauncher launcher, IOperationClock? clock = null)
    {
        this.power = power;
        this.processes = processes;
        this.launcher = launcher;
        this.clock = clock ?? new OperationClock();
        stopToken = stop.Token;
        closer = new(processes, this.clock);
    }

    public CoordinatorSnapshot Snapshot => Volatile.Read(ref snapshot);
    public bool DisableAutomaticClosing
    {
        get => Volatile.Read(ref closingVeto) != 0;
        set => Volatile.Write(ref closingVeto, value ? 1 : 0);
    }

    public Task<TransitionResult> ActivateAsync(Profile profile, CancellationToken cancellationToken = default)
    {
        var validation = ConfigurationValidator.Validate(Configuration.Empty with { Profiles = [profile] });
        if (!validation.IsValid)
            return Task.FromResult(new TransitionResult(TransitionOutcome.Invalid, Snapshot,
                validation.Issues.Select(i => new OperationResult(OperationOutcome.Failed, "Validate profile", i.Location, i.Message)).ToImmutableArray()));
        // Records and ImmutableArray ensure later editor changes cannot mutate this execution definition.
        return TransitionAsync(profile, cancellationToken);
    }

    public Task<TransitionResult> DeactivateAsync(CancellationToken cancellationToken = default) =>
        TransitionAsync(null, cancellationToken);

    private async Task<TransitionResult> TransitionAsync(Profile? incoming, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref exitRequested) != 0) return Reply(TransitionOutcome.Closed);
        if (!await transitionGate.WaitAsync(0, CancellationToken.None).ConfigureAwait(false)) return Reply(TransitionOutcome.Busy);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stopToken);
        var token = linked.Token;
        var touched = false;
        try
        {
            if (Volatile.Read(ref exitRequested) != 0) return Reply(TransitionOutcome.Closed);
            token.ThrowIfCancellationRequested();
            MarkBusy();
            touched = true;
            // Do not cancel the drain itself: an in-flight write must return its baseline before restoration.
            await StopMonitorAsync().ConfigureAwait(false);
            results.Clear();
            hasWarnings = false;
            monitorWarnings.Clear();
            attempts.Clear();
            active = null;
            await RestorePrioritiesAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (incoming is null)
            {
                await RestorePowerAsync(token).ConfigureAwait(false);
                Publish();
                return Reply(TransitionOutcome.Completed);
            }
            active = incoming;
            if (powerRestorePending)
                Add(new(OperationOutcome.Warning, "Power restoration", incoming.Name, "An earlier session baseline remains pending; it will not be replaced."));
            if (!sessionCaptured)
            {
                sessionCaptured = true;
                var capture = await power.ReadActiveAsync(token).ConfigureAwait(false);
                baseline = capture.Result.Outcome == OperationOutcome.Succeeded && capture.PlanId != Guid.Empty ? capture.PlanId : null;
                Add(capture.Result);
            }
            token.ThrowIfCancellationRequested();
            if (incoming.PowerPlanId is { } destination)
            {
                if (baseline is null)
                    Add(new(OperationOutcome.Warning, "Set power plan", incoming.Name, "Baseline capture failed; power changes are disabled until deactivation."));
                else
                {
                    var change = await power.SetActiveAsync(destination, token).ConfigureAwait(false);
                    // Record completion even if cancellation arrived while the adapter was writing.
                    if (change.Outcome == OperationOutcome.Succeeded) powerOwned = true;
                    Add(change);
                }
            }
            token.ThrowIfCancellationRequested();
            var closingPaths = incoming.Rules.Where(r => r.Action == ActivationAction.Close).Select(r => r.ExecutablePath).ToArray();
            if (closingPaths.Length != 0)
                foreach (var result in await closer.ExecuteAsync(closingPaths, incoming.AllowsClosing,
                    () => DisableAutomaticClosing, token).ConfigureAwait(false)) Add(result);
            foreach (var rule in incoming.Rules.Where(r => r.Action == ActivationAction.Launch))
            {
                token.ThrowIfCancellationRequested();
                Add(await launcher.LaunchAsync(rule, token).ConfigureAwait(false));
            }
            var currentGeneration = Volatile.Read(ref generation);
            await ScanPrioritiesAsync(incoming, currentGeneration, false, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (Volatile.Read(ref exitRequested) == 0) StartMonitor(incoming, currentGeneration);
            Publish();
            return Reply(TransitionOutcome.Completed);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (touched)
            {
                active = null;
                MarkRestorationPending();
                Add(new(OperationOutcome.Warning, "Transition", "Profile", "Transition cancelled; completed application actions are not undone. Deactivate retries outstanding restoration."));
                Publish();
            }
            return Reply(TransitionOutcome.Cancelled);
        }
        catch (Exception ex)
        {
            // Top-level containment: record failure without raw exception messages/launch arguments.
            active = null;
            MarkRestorationPending();
            Add(new(OperationOutcome.Failed, "Transition", "Profile", $"Unexpected adapter failure ({ex.GetType().Name}); restoration may remain pending."));
            Publish();
            return Reply(TransitionOutcome.Failed);
        }
        finally { transitionGate.Release(); }
    }

    private async Task RestorePrioritiesAsync(CancellationToken token)
    {
        foreach (var (identity, record) in restorations.ToArray())
        {
            token.ThrowIfCancellationRequested();
            var state = await processes.GetStateAsync(record.Target, token).ConfigureAwait(false);
            if (state.State is ProcessState.Exited or ProcessState.IdentityMismatch)
            {
                restorations.Remove(identity);
                Add(new(OperationOutcome.Skipped, "Restore priority", record.Target.ExecutablePath, "Original process is gone; no write performed."));
                continue;
            }
            if (state.State == ProcessState.Unavailable)
            {
                restorations[identity] = record with { Pending = true };
                Add(state.Result with { Action = "Restore priority", Outcome = OperationOutcome.Warning });
                continue;
            }
            token.ThrowIfCancellationRequested();
            var restore = await processes.SetPriorityAsync(record.Target, record.Priority, token).ConfigureAwait(false);
            Add(restore.Result with { Action = "Restore priority" });
            if (Applied(restore, record.Priority)) restorations.Remove(identity);
            else restorations[identity] = record with { Pending = true };
        }
    }

    private async Task RestorePowerAsync(CancellationToken token)
    {
        if (powerOwned && baseline is { } original)
        {
            token.ThrowIfCancellationRequested();
            var restore = await power.SetActiveAsync(original, token).ConfigureAwait(false);
            Add(restore with { Action = "Restore power plan" });
            if (restore.Outcome == OperationOutcome.Succeeded) { powerOwned = false; powerRestorePending = false; }
            else powerRestorePending = true;
        }
        if (!powerOwned) { baseline = null; sessionCaptured = false; }
    }

    private async Task ScanPrioritiesAsync(Profile profile, long expectedGeneration, bool monitoring, CancellationToken token)
    {
        var rules = profile.Rules.Where(r => r.Priority is not null)
            .ToDictionary(r => ConfigurationValidator.NormalizeLocalPath(r.ExecutablePath, true)!, StringComparer.OrdinalIgnoreCase);
        if (rules.Count == 0) return;
        CheckGeneration(expectedGeneration, token);
        var scan = await processes.ScanAsync(token).ConfigureAwait(false);
        CheckGeneration(expectedGeneration, token);
        foreach (var issue in scan.Issues) Add(issue, monitoring);
        // Retire only verified exited/reused identities. Incomplete enumeration is not evidence of exit.
        var live = scan.Processes.Select(p => p.Identity).ToHashSet();
        foreach (var identity in attempts.Keys.Concat(restorations.Keys).Distinct().Where(id => !live.Contains(id)).ToArray())
        {
            CheckGeneration(expectedGeneration, token);
            var target = restorations.TryGetValue(identity, out var saved) ? saved.Target : attempts[identity].Target;
            var state = await processes.GetStateAsync(target, token).ConfigureAwait(false);
            if (state.State is ProcessState.Exited or ProcessState.IdentityMismatch)
            {
                restorations.Remove(identity);
                attempts.Remove(identity);
            }
        }
        foreach (var target in scan.Processes.DistinctBy(p => p.Identity))
        {
            CheckGeneration(expectedGeneration, token);
            if (!rules.TryGetValue(target.ExecutablePath, out var rule)) continue;
            if (attempts.TryGetValue(target.Identity, out var attempt) &&
                (attempt.Applied || attempt.Failures >= 5 || clock.Elapsed < attempt.RetryAt)) continue;
            if ((!attempts.ContainsKey(target.Identity) && attempts.Count >= TrackingLimit) ||
                (!restorations.ContainsKey(target.Identity) && restorations.Count >= TrackingLimit))
            {
                Add(new(OperationOutcome.Warning, "Apply priority", "Processes", "Tracking limit reached; new changes skipped to preserve restoration records."), monitoring);
                continue;
            }
            CheckGeneration(expectedGeneration, token);
            var change = await processes.SetPriorityAsync(target, rule.Priority!.Value, token).ConfigureAwait(false);
            // Never drop a completed in-flight write's baseline, even after generation invalidation.
            if (change.MayHaveChanged && change.PreviousPriority is { } original)
                restorations.TryAdd(target.Identity, new(target, original));
            Add(change.Result, monitoring);
            var failures = (attempt?.Failures ?? 0) + 1;
            attempts[target.Identity] = new(target, Applied(change, rule.Priority.Value), failures,
                clock.Elapsed + TimeSpan.FromSeconds(Math.Min(30, Math.Pow(2, failures))));
        }
    }

    private static bool Applied(PriorityChangeResult result, ProcessPriority requested) =>
        result.Result.Outcome == OperationOutcome.Succeeded ||
        (result.Result.Outcome == OperationOutcome.Skipped && result.PreviousPriority == requested);

    private void StartMonitor(Profile profile, long expectedGeneration)
    {
        if (!profile.Rules.Any(r => r.Priority is not null)) return;
        monitorCancellation = CancellationTokenSource.CreateLinkedTokenSource(stopToken);
        monitor = MonitorAsync(profile, expectedGeneration, monitorCancellation.Token);
    }

    private async Task MonitorAsync(Profile profile, long expectedGeneration, CancellationToken token)
    {
        try
        {
            while (true)
            {
                await clock.DelayAsync(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
                CheckGeneration(expectedGeneration, token);
                await ScanPrioritiesAsync(profile, expectedGeneration, true, token).ConfigureAwait(false);
                CheckGeneration(expectedGeneration, token);
                Publish(monitoring: true);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || expectedGeneration != Volatile.Read(ref generation)) { }
        catch (Exception ex)
        {
            Add(new(OperationOutcome.Failed, "Monitor", profile.Name, $"Monitoring stopped ({ex.GetType().Name}); deactivate or reactivate to retry."));
            Publish(monitoring: true);
        }
    }

    private async Task StopMonitorAsync()
    {
        Interlocked.Increment(ref generation);
        monitorCancellation?.Cancel();
        await monitor.ConfigureAwait(false);
        monitorCancellation?.Dispose();
        monitorCancellation = null;
        monitor = Task.CompletedTask;
    }

    private void CheckGeneration(long expected, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (expected != Volatile.Read(ref generation)) throw new OperationCanceledException(token);
    }

    public Task<TransitionResult> ExitAsync()
    {
        lock (lifecycle)
        {
            if (exitTask is not null) return exitTask;
            Volatile.Write(ref exitRequested, 1);
            Interlocked.Increment(ref generation);
            stop.Cancel();
            exitTask = BoundedExitAsync();
            return exitTask;
        }
    }

    private async Task<TransitionResult> BoundedExitAsync()
    {
        // Defer work outside the lifecycle lock and ensure synchronous fake adapters cannot block ExitAsync.
        await Task.Yield();
        using var deadlineCancellation = new CancellationTokenSource();
        using var cleanupCancellation = new CancellationTokenSource();
        var deadline = clock.DelayAsync(TimeSpan.FromSeconds(10), deadlineCancellation.Token);
        var cleanup = CleanupAsync(cleanupCancellation.Token);
        if (await Task.WhenAny(cleanup, deadline).ConfigureAwait(false) == cleanup)
        {
            deadlineCancellation.Cancel();
            return await cleanup.ConfigureAwait(false);
        }
        cleanupCancellation.Cancel();
        lock (lifecycle)
        {
            snapshot = Snapshot with
            {
                Status = Snapshot.Status == CoordinatorStatus.Exited ? CoordinatorStatus.Exited : CoordinatorStatus.Exiting,
                IsBusy = Snapshot.Status != CoordinatorStatus.Exited,
                CleanupIncomplete = true
            };
        }
        // CleanupAsync observes all failures and retains its token until an outstanding native call returns.
        // It cannot start another write after timeout; a caller may now exit the application.
        return new(TransitionOutcome.TimedOut, Snapshot,
            [new(OperationOutcome.Warning, "Exit", "Restoration", "Cleanup exceeded 10 seconds. An in-flight operation or restoration may remain; crash recovery is not available.")]);
    }

    private async Task<TransitionResult> CleanupAsync(CancellationToken token)
    {
        var acquired = false;
        try
        {
            // Even after the caller's deadline, drain the outstanding operation before releasing monitor resources.
            // The cancelled cleanup token prevents any subsequent restoration write.
            await transitionGate.WaitAsync().ConfigureAwait(false);
            acquired = true;
            MarkBusy();
            await StopMonitorAsync().ConfigureAwait(false);
            active = null;
            attempts.Clear();
            token.ThrowIfCancellationRequested();
            await RestorePrioritiesAsync(token).ConfigureAwait(false);
            await RestorePowerAsync(token).ConfigureAwait(false);
            Publish(exited: true);
            return Reply(restorations.Count == 0 && !powerOwned ? TransitionOutcome.Completed : TransitionOutcome.Incomplete);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (acquired) { active = null; MarkRestorationPending(); Publish(exited: true, incomplete: true); }
            return Reply(TransitionOutcome.TimedOut);
        }
        catch (Exception ex)
        {
            if (acquired)
            {
                active = null;
                MarkRestorationPending();
                Add(new(OperationOutcome.Failed, "Exit", "Restoration", $"Cleanup failed ({ex.GetType().Name})."));
                Publish(exited: true, incomplete: true);
            }
            return Reply(TransitionOutcome.Failed);
        }
        finally
        {
            if (acquired) transitionGate.Release();
            stop.Dispose();
        }
    }

    private void MarkRestorationPending()
    {
        foreach (var (identity, record) in restorations.ToArray())
            restorations[identity] = record with { Pending = true };
        if (powerOwned) powerRestorePending = true;
    }

    private void Add(OperationResult result, bool deduplicate = false)
    {
        if (result.Outcome is OperationOutcome.Warning or OperationOutcome.Failed) hasWarnings = true;
        if (deduplicate && result.Outcome is OperationOutcome.Warning or OperationOutcome.Failed)
        {
            if (monitorWarnings.Contains(result)) return;
            // Bound warning keys as well as result history; after saturation suppress further monitor warnings.
            if (monitorWarnings.Count >= 1000) return;
            monitorWarnings.Add(result);
        }
        if (results.Count == 1000) results.Dequeue();
        results.Enqueue(result);
    }

    private void MarkBusy()
    {
        lock (lifecycle) snapshot = Snapshot with { IsBusy = true };
    }

    private void Publish(bool exited = false, bool incomplete = false, bool monitoring = false)
    {
        var pending = restorations.Count != 0 || powerOwned;
        var status = exited ? CoordinatorStatus.Exited :
            Volatile.Read(ref exitRequested) != 0 ? CoordinatorStatus.Exiting :
            active is not null ? (hasWarnings ? CoordinatorStatus.ActiveWithWarnings : CoordinatorStatus.Active) :
            pending ? CoordinatorStatus.InactiveRestorationPending : CoordinatorStatus.Inactive;
        lock (lifecycle)
            snapshot = new(status, active, monitoring && Snapshot.IsBusy, restorations.Count, powerOwned,
                incomplete || (exited && pending) || Snapshot.CleanupIncomplete, results.ToImmutableArray(),
                restorations.Values.Count(r => r.Pending), powerRestorePending);
    }

    private TransitionResult Reply(TransitionOutcome outcome)
    {
        var current = Snapshot;
        return new(outcome, current, current.Results);
    }

    public async ValueTask DisposeAsync() => await ExitAsync().ConfigureAwait(false);
    private sealed record Restoration(ProcessTarget Target, ProcessPriority Priority, bool Pending = false);
    private sealed record Attempt(ProcessTarget Target, bool Applied, int Failures, TimeSpan RetryAt);
}
