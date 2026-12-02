using SetupSwitch.Core;

namespace SetupSwitch.Tests;

[Trait("Category", "Unit")]
public sealed class CoordinatorConcurrencyTests
{
    [Fact]
    public async Task RepeatedActivationAndDeactivationReturnBusyWithoutQueueing()
    {
        var rig = new CoordinatorRig();
        await using var coordinator = rig.Coordinator;
        var entered = Signal();
        var release = Signal();
        rig.Launcher.BeforeLaunch = async _ => { entered.TrySetResult(); await release.Task; };
        var activation = coordinator.ActivateAsync(CoordinatorRig.Profile(action: ActivationAction.Launch));
        await entered.Task;
        try
        {
            for (var i = 0; i < 10; i++)
                Assert.Equal(TransitionOutcome.Busy, (await coordinator.ActivateAsync(CoordinatorRig.Profile())).Outcome);
            Assert.Equal(TransitionOutcome.Busy, (await coordinator.DeactivateAsync()).Outcome);
            Assert.True(coordinator.Snapshot.IsBusy);
        }
        finally { release.TrySetResult(); }
        Assert.Equal(TransitionOutcome.Completed, (await activation).Outcome);
        Assert.Equal(1, rig.Calls.Count(c => c == "launch"));
    }

    [Fact]
    public async Task StaleScanCannotWriteAfterDeactivationBegins()
    {
        var rig = new CoordinatorRig();
        await using var coordinator = rig.Coordinator;
        await coordinator.ActivateAsync(CoordinatorRig.Profile());
        rig.Processes.Add();
        var entered = Signal();
        var release = Signal();
        rig.Processes.BeforeScan = async _ => { entered.TrySetResult(); await release.Task; };
        rig.Clock.Advance(TimeSpan.FromSeconds(2));
        await entered.Task;
        var deactivate = coordinator.DeactivateAsync();
        Assert.False(deactivate.IsCompleted);
        release.TrySetResult();
        await deactivate;
        Assert.Empty(rig.Processes.Writes);
        var scans = rig.Processes.Scans;
        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(scans, rig.Processes.Scans);
        Assert.Equal(CoordinatorStatus.Inactive, coordinator.Snapshot.Status);
    }

    [Fact]
    public async Task TransitionDrainsInFlightWriteAndRestoresItsReturnedBaseline()
    {
        var rig = new CoordinatorRig();
        await using var coordinator = rig.Coordinator;
        await coordinator.ActivateAsync(CoordinatorRig.Profile());
        var id = rig.Processes.Add();
        var entered = Signal();
        var release = Signal();
        rig.Processes.BeforeWrite = async (_, priority, _) =>
        {
            if (priority == ProcessPriority.AboveNormal) { entered.TrySetResult(); await release.Task; }
        };
        rig.Clock.Advance(TimeSpan.FromSeconds(2));
        await entered.Task;
        var deactivate = coordinator.DeactivateAsync();
        Assert.False(deactivate.IsCompleted);
        release.TrySetResult();
        await deactivate;
        Assert.Equal([ProcessPriority.AboveNormal, ProcessPriority.BelowNormal], rig.Processes.Writes.Select(w => w.Priority));
        Assert.Equal(ProcessPriority.BelowNormal, rig.Processes.Priorities[id]);
        Assert.Equal(0, coordinator.Snapshot.PriorityRestorations);
    }

    [Fact]
    public async Task CancellationKeepsCompletedChangesForExplicitRestoration()
    {
        var rig = new CoordinatorRig();
        await using var coordinator = rig.Coordinator;
        var original = rig.Power.Current;
        using var cancellation = new CancellationTokenSource();
        rig.Launcher.BeforeLaunch = _ => { cancellation.Cancel(); return Task.CompletedTask; };
        var activation = await coordinator.ActivateAsync(CoordinatorRig.Profile(plan: Guid.NewGuid(), action: ActivationAction.Launch), cancellation.Token);
        Assert.Equal(TransitionOutcome.Cancelled, activation.Outcome);
        Assert.Equal(CoordinatorStatus.InactiveRestorationPending, coordinator.Snapshot.Status);
        Assert.True(coordinator.Snapshot.PowerRestorationPending);
        Assert.NotEqual(original, rig.Power.Current);
        Assert.Equal(1, rig.Calls.Count(c => c == "launch"));
        await coordinator.DeactivateAsync();
        Assert.Equal(original, rig.Power.Current);
        Assert.Equal(1, rig.Calls.Count(c => c == "launch"));
    }

    [Fact]
    public async Task ExitCancelsActivationAndRestoresBeforeClosingSession()
    {
        var rig = new CoordinatorRig();
        var coordinator = rig.Coordinator;
        var original = rig.Power.Current;
        var entered = Signal();
        rig.Launcher.BeforeLaunch = async token =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
        };
        var activation = coordinator.ActivateAsync(CoordinatorRig.Profile(plan: Guid.NewGuid(), action: ActivationAction.Launch));
        await entered.Task;
        var exit = await coordinator.ExitAsync();
        Assert.Equal(TransitionOutcome.Cancelled, (await activation).Outcome);
        Assert.Equal(TransitionOutcome.Completed, exit.Outcome);
        Assert.Equal(original, rig.Power.Current);
        Assert.Equal(CoordinatorStatus.Exited, coordinator.Snapshot.Status);
        Assert.False(coordinator.Snapshot.CleanupIncomplete);
    }

    [Fact]
    public async Task ExitDeadlineReturnsWithoutRacingRestoreAgainstUncooperativeWrite()
    {
        var rig = new CoordinatorRig();
        var coordinator = rig.Coordinator;
        var id = rig.Processes.Add();
        var entered = Signal();
        var release = Signal();
        rig.Processes.BeforeWrite = async (_, _, _) => { entered.TrySetResult(); await release.Task; };
        var activation = coordinator.ActivateAsync(CoordinatorRig.Profile());
        await entered.Task;
        var exit = coordinator.ExitAsync();
        await CoordinatorRig.UntilAsync(() => rig.Clock.Pending > 0);
        rig.Clock.Advance(TimeSpan.FromSeconds(10));
        var result = await exit;
        Assert.Equal(TransitionOutcome.TimedOut, result.Outcome);
        Assert.True(result.Snapshot.CleanupIncomplete);
        Assert.Empty(rig.Processes.Writes);
        release.TrySetResult();
        await activation;
        Assert.Single(rig.Processes.Writes);
        Assert.Equal(ProcessPriority.AboveNormal, rig.Processes.Priorities[id]);
        Assert.Equal(TransitionOutcome.Closed, (await coordinator.DeactivateAsync()).Outcome);
        Assert.True(coordinator.Snapshot.CleanupIncomplete);
    }

    [Fact]
    public async Task ExitDeadlineDuringMonitorDrainRetainsLateBaselineWithoutStartingRestore()
    {
        var rig = new CoordinatorRig();
        var coordinator = rig.Coordinator;
        await coordinator.ActivateAsync(CoordinatorRig.Profile());
        rig.Processes.Add();
        var entered = Signal();
        var release = Signal();
        rig.Processes.BeforeWrite = async (_, _, _) => { entered.TrySetResult(); await release.Task; };
        rig.Clock.Advance(TimeSpan.FromSeconds(2));
        await entered.Task;
        var exit = coordinator.ExitAsync();
        await CoordinatorRig.UntilAsync(() => rig.Clock.Pending > 0);
        rig.Clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(TransitionOutcome.TimedOut, (await exit).Outcome);
        release.TrySetResult();
        await CoordinatorRig.UntilAsync(() => coordinator.Snapshot.Status == CoordinatorStatus.Exited);
        Assert.Single(rig.Processes.Writes);
        Assert.Equal(1, coordinator.Snapshot.PriorityRestorations);
        Assert.Equal(1, coordinator.Snapshot.PendingPriorityRestorations);
        Assert.True(coordinator.Snapshot.CleanupIncomplete);
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
