using SetupSwitch.Core;

namespace SetupSwitch.Tests;

[Trait("Category", "Unit")]
public sealed class CoordinatorMonitorTests
{
    [Fact]
    public async Task NewProcessesGetPriorityButLaunchAndCloseNeverReplay()
    {
        var rig = new CoordinatorRig();
        await using var coordinator = rig.Coordinator;
        var profile = CoordinatorRig.Profile(action: ActivationAction.Launch);
        await coordinator.ActivateAsync(profile);
        var id = rig.Processes.Add();
        rig.Clock.Advance(TimeSpan.FromSeconds(2));
        await CoordinatorRig.UntilAsync(() => rig.Processes.Writes.Count == 1 && rig.Clock.Pending == 1);
        Assert.Equal(ProcessPriority.AboveNormal, rig.Processes.Priorities[id]);
        rig.Processes.Priorities[id] = ProcessPriority.Normal; // A manual change is not fought.
        rig.Clock.Advance(TimeSpan.FromSeconds(2));
        await CoordinatorRig.UntilAsync(() => rig.Processes.Scans == 3 && rig.Clock.Pending == 1);
        Assert.Equal(ProcessPriority.Normal, rig.Processes.Priorities[id]);
        Assert.Equal(1, rig.Calls.Count(c => c == "launch"));
        Assert.DoesNotContain("close", rig.Calls);
        await coordinator.DeactivateAsync();
        Assert.Equal(ProcessPriority.BelowNormal, rig.Processes.Priorities[id]);
    }

    [Fact]
    public async Task EditDoesNotChangeSnapshotUntilExplicitReactivation()
    {
        var rig = new CoordinatorRig();
        await using var coordinator = rig.Coordinator;
        var id = rig.Processes.Add();
        var profile = CoordinatorRig.Profile();
        await coordinator.ActivateAsync(profile);
        var edited = profile with { Rules = [profile.Rules[0] with { Priority = ProcessPriority.Idle }] };
        Assert.Equal(ProcessPriority.AboveNormal, coordinator.Snapshot.ActiveProfile!.Rules[0].Priority);
        await coordinator.ActivateAsync(edited);
        Assert.Equal(ProcessPriority.Idle, rig.Processes.Priorities[id]);
        await coordinator.DeactivateAsync();
        Assert.Equal(ProcessPriority.BelowNormal, rig.Processes.Priorities[id]);
    }

    [Fact]
    public async Task PersistentDenialRetriesAreBoundedAndWarningsDeduplicated()
    {
        var rig = new CoordinatorRig();
        await using var coordinator = rig.Coordinator;
        var id = rig.Processes.Add();
        rig.Processes.Denied[id] = 0;
        await coordinator.ActivateAsync(CoordinatorRig.Profile());
        for (var i = 0; i < 10; i++)
        {
            var before = rig.Processes.Scans;
            rig.Clock.Advance(TimeSpan.FromSeconds(30));
            await CoordinatorRig.UntilAsync(() => rig.Processes.Scans > before && rig.Clock.Pending == 1);
        }
        Assert.Equal(5, rig.Calls.Count(c => c == "priority:AboveNormal"));
        Assert.InRange(coordinator.Snapshot.Results.Count(r => r.Reason == "Unavailable"), 1, 2);
        Assert.Equal(0, coordinator.Snapshot.PriorityRestorations);
        rig.Processes.Denied.Clear();
        await coordinator.ActivateAsync(CoordinatorRig.Profile());
        Assert.Equal(ProcessPriority.AboveNormal, rig.Processes.Priorities[id]);
    }

    [Fact]
    public async Task ExitedCachedIdentityCanBeReplacedAndNewIdentityReceivesRule()
    {
        var rig = new CoordinatorRig();
        await using var coordinator = rig.Coordinator;
        var old = rig.Processes.Add();
        await coordinator.ActivateAsync(CoordinatorRig.Profile());
        rig.Processes.Priorities.TryRemove(old, out _);
        var replacement = rig.Processes.Add(creation: 200, priority: ProcessPriority.Normal);
        rig.Clock.Advance(TimeSpan.FromSeconds(2));
        await CoordinatorRig.UntilAsync(() => rig.Processes.Writes.Count == 2 && rig.Clock.Pending == 1);
        Assert.Equal(1, coordinator.Snapshot.PriorityRestorations);
        await coordinator.DeactivateAsync();
        Assert.Equal(ProcessPriority.Normal, rig.Processes.Priorities[replacement]);
        Assert.Equal(1, rig.Processes.Writes.Count(w => w.Identity == old));
    }

    [Fact]
    public async Task MonitorFailureIsObservedAndShownInsteadOfSilentlyAbandoningTask()
    {
        var rig = new CoordinatorRig();
        await using var coordinator = rig.Coordinator;
        await coordinator.ActivateAsync(CoordinatorRig.Profile());
        rig.Processes.BeforeScan = _ => throw new InvalidOperationException("private data must not be logged");
        rig.Clock.Advance(TimeSpan.FromSeconds(2));
        await CoordinatorRig.UntilAsync(() => coordinator.Snapshot.Status == CoordinatorStatus.ActiveWithWarnings);
        Assert.Contains(coordinator.Snapshot.Results, r => r.Action == "Monitor" && r.Outcome == OperationOutcome.Failed);
        Assert.DoesNotContain(coordinator.Snapshot.Results, r => r.Reason.Contains("private data"));
        await coordinator.DeactivateAsync();
        Assert.Equal(CoordinatorStatus.Inactive, coordinator.Snapshot.Status);
    }

    [Fact]
    public async Task RefusedCloseTimesOutButLaunchAndPriorityContinueWithoutReplayAfterReopen()
    {
        var rig = new CoordinatorRig();
        await using var coordinator = rig.Coordinator;
        var old = rig.Processes.Add();
        rig.Processes.CloseExits = false;
        coordinator.DisableAutomaticClosing = false;
        var profile = CoordinatorRig.Profile(action: ActivationAction.Close) with { AllowsClosing = true };
        profile = profile with { Rules = profile.Rules.Add(new(@"C:\Apps\other.exe", ActivationAction.Launch)) };
        var activation = coordinator.ActivateAsync(profile);
        await CoordinatorRig.UntilAsync(() => rig.Clock.Pending > 0);
        rig.Clock.Advance(TimeSpan.FromSeconds(5));
        await activation;
        Assert.Equal(ProcessPriority.AboveNormal, rig.Processes.Priorities[old]);
        Assert.Equal(CoordinatorStatus.ActiveWithWarnings, coordinator.Snapshot.Status);
        Assert.Contains(coordinator.Snapshot.Results, r => r.Reason.Contains("still running"));
        rig.Processes.Priorities.TryRemove(old, out _);
        var reopened = rig.Processes.Add(creation: 200);
        rig.Clock.Advance(TimeSpan.FromSeconds(2));
        await CoordinatorRig.UntilAsync(() => rig.Processes.Priorities[reopened] == ProcessPriority.AboveNormal && rig.Clock.Pending == 1);
        Assert.Equal(1, rig.Calls.Count(c => c == "close"));
        Assert.Equal(1, rig.Calls.Count(c => c == "launch"));
    }

    [Fact]
    public async Task TrackingAndResultLimitsSkipNewChangesWithoutDiscardingOwnedBaselines()
    {
        var rig = new CoordinatorRig();
        await using var coordinator = rig.Coordinator;
        for (var pid = 1; pid <= 10005; pid++) rig.Processes.Add(pid);
        await coordinator.ActivateAsync(CoordinatorRig.Profile());
        Assert.Equal(10000, coordinator.Snapshot.PriorityRestorations);
        Assert.Equal(10000, rig.Processes.Writes.Count);
        Assert.Equal(1000, coordinator.Snapshot.Results.Length);
        Assert.Contains(coordinator.Snapshot.Results, r => r.Reason.Contains("Tracking limit"));
        await coordinator.DeactivateAsync();
        Assert.All(rig.Processes.Priorities.Values, priority => Assert.Equal(ProcessPriority.BelowNormal, priority));
        Assert.Equal(0, coordinator.Snapshot.PriorityRestorations);
    }

    [Fact]
    public async Task DeniedPriorityBacksOffInsteadOfWritingOnEveryScan()
    {
        var rig = new CoordinatorRig();
        await using var coordinator = rig.Coordinator;
        var id = rig.Processes.Add();
        rig.Processes.Denied[id] = 0;
        await coordinator.ActivateAsync(CoordinatorRig.Profile());
        foreach (var expectedAttempts in new[] { 2, 2, 3 })
        {
            var before = rig.Processes.Scans;
            rig.Clock.Advance(TimeSpan.FromSeconds(2));
            await CoordinatorRig.UntilAsync(() => rig.Processes.Scans > before && rig.Clock.Pending == 1);
            Assert.Equal(expectedAttempts, rig.Calls.Count(c => c == "priority:AboveNormal"));
        }
    }
}
