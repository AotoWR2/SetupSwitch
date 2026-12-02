using SetupSwitch.Core;

namespace SetupSwitch.Tests;

[Trait("Category", "Unit")]
public sealed class CoordinatorTests
{
    [Fact]
    public async Task RemovedHighValueRejectsActivationWithoutDisturbingActiveProfile()
    {
        var rig = new CoordinatorRig();
        await using var coordinator = rig.Coordinator;
        var active = CoordinatorRig.Profile();
        await coordinator.ActivateAsync(active);
        var calls = rig.Calls.ToArray();
        await coordinator.ActivateAsync(CoordinatorRig.Profile("Unsafe", priority: (ProcessPriority)4));
        Assert.Same(active, coordinator.Snapshot.ActiveProfile);
        Assert.Equal(calls, rig.Calls);
    }

    [Fact]
    public async Task PowerBaselineSurvivesSwitchesReactivationAndLeaveUnchanged()
    {
        var rig = new CoordinatorRig();
        await using var coordinator = rig.Coordinator;
        var original = rig.Power.Current;
        var a = CoordinatorRig.Profile("A", Guid.NewGuid(), null);
        var b = CoordinatorRig.Profile("B", Guid.NewGuid(), null);
        await coordinator.ActivateAsync(a);
        await coordinator.ActivateAsync(b);
        await coordinator.ActivateAsync(b);
        await coordinator.ActivateAsync(CoordinatorRig.Profile("C", priority: null));
        Assert.Equal(b.PowerPlanId, rig.Power.Current);
        Assert.Equal(1, rig.Power.Captures);
        await coordinator.DeactivateAsync();
        Assert.Equal(original, rig.Power.Current);
        Assert.Equal(CoordinatorStatus.Inactive, coordinator.Snapshot.Status);
    }

    [Fact]
    public async Task CaptureFailurePreventsEveryPowerWriteUntilSessionEndsButOtherWorkContinues()
    {
        var rig = new CoordinatorRig();
        await using var coordinator = rig.Coordinator;
        rig.Processes.Add();
        rig.Power.CaptureFails = true;
        var profile = CoordinatorRig.Profile(plan: Guid.NewGuid(), action: ActivationAction.Launch);
        await coordinator.ActivateAsync(profile);
        await coordinator.ActivateAsync(profile);
        Assert.Empty(rig.Power.Writes);
        Assert.Contains("launch", rig.Calls);
        Assert.Contains("priority:AboveNormal", rig.Calls);
        Assert.Equal(1, rig.Power.Captures);
        await coordinator.DeactivateAsync();
        rig.Power.CaptureFails = false;
        await coordinator.ActivateAsync(profile);
        Assert.Equal(2, rig.Power.Captures);
        Assert.Equal(profile.PowerPlanId, rig.Power.Current);
    }

    [Fact]
    public async Task LeaveUnchangedCapturesBaselineAndDoesNotUndoUnownedExternalChange()
    {
        var rig = new CoordinatorRig();
        await using var coordinator = rig.Coordinator;
        await coordinator.ActivateAsync(CoordinatorRig.Profile(priority: null));
        var external = rig.Power.Current = Guid.NewGuid();
        await coordinator.DeactivateAsync();
        Assert.Equal(external, rig.Power.Current);
        Assert.Empty(rig.Power.Writes);
    }

    [Fact]
    public async Task MissingPowerBaselineRemainsPendingAcrossNewActivation()
    {
        var rig = new CoordinatorRig();
        await using var coordinator = rig.Coordinator;
        var original = rig.Power.Current;
        await coordinator.ActivateAsync(CoordinatorRig.Profile(plan: Guid.NewGuid(), priority: null));
        rig.Power.Unavailable.Add(original);
        await coordinator.DeactivateAsync();
        Assert.Equal(CoordinatorStatus.InactiveRestorationPending, coordinator.Snapshot.Status);
        rig.Power.Current = Guid.NewGuid(); // External changes never replace the pending baseline.
        await coordinator.ActivateAsync(CoordinatorRig.Profile(plan: Guid.NewGuid(), priority: null));
        Assert.Equal(1, rig.Power.Captures);
        Assert.True(coordinator.Snapshot.PowerRestorationPending);
        Assert.Equal(CoordinatorStatus.ActiveWithWarnings, coordinator.Snapshot.Status);
        rig.Power.Unavailable.Remove(original);
        await coordinator.DeactivateAsync();
        Assert.Equal(original, rig.Power.Current);
        Assert.False(coordinator.Snapshot.PowerRestorationOwned);
    }

    [Fact]
    public async Task SwitchRestoresOriginalBeforeApplyingIncomingPriority()
    {
        var rig = new CoordinatorRig();
        await using var coordinator = rig.Coordinator;
        var id = rig.Processes.Add();
        await coordinator.ActivateAsync(CoordinatorRig.Profile());
        await coordinator.ActivateAsync(CoordinatorRig.Profile("B", priority: ProcessPriority.Normal));
        Assert.Equal([ProcessPriority.AboveNormal, ProcessPriority.BelowNormal, ProcessPriority.Normal], rig.Processes.Writes.Select(w => w.Priority));
        await coordinator.DeactivateAsync();
        Assert.Equal(ProcessPriority.BelowNormal, rig.Processes.Priorities[id]);
    }

    [Fact]
    public async Task FailedRestoreThenNewRuleKeepsEarliestOriginal()
    {
        var rig = new CoordinatorRig();
        await using var coordinator = rig.Coordinator;
        var id = rig.Processes.Add();
        await coordinator.ActivateAsync(CoordinatorRig.Profile());
        rig.Processes.FailWrite = (_, p) => p == ProcessPriority.BelowNormal;
        await coordinator.ActivateAsync(CoordinatorRig.Profile("B", priority: ProcessPriority.Normal));
        Assert.Equal(ProcessPriority.Normal, rig.Processes.Priorities[id]);
        Assert.Equal(CoordinatorStatus.ActiveWithWarnings, coordinator.Snapshot.Status);
        Assert.Equal(1, coordinator.Snapshot.PriorityRestorations);
        Assert.Equal(1, coordinator.Snapshot.PendingPriorityRestorations);
        rig.Processes.FailWrite = null;
        await coordinator.DeactivateAsync();
        Assert.Equal(ProcessPriority.BelowNormal, rig.Processes.Priorities[id]);
        Assert.Equal(0, coordinator.Snapshot.PriorityRestorations);
    }

    [Fact]
    public async Task UncertainWriteRetainsBaselineAndUnavailableRestoreCanBeRetried()
    {
        var rig = new CoordinatorRig();
        await using var coordinator = rig.Coordinator;
        var id = rig.Processes.Add();
        rig.Processes.FailWrite = (_, _) => true;
        rig.Processes.UncertainFailure = true;
        await coordinator.ActivateAsync(CoordinatorRig.Profile());
        Assert.Equal(1, coordinator.Snapshot.PriorityRestorations);
        rig.Processes.Denied[id] = 0;
        await coordinator.DeactivateAsync();
        Assert.Equal(CoordinatorStatus.InactiveRestorationPending, coordinator.Snapshot.Status);
        rig.Processes.Denied.Clear();
        rig.Processes.FailWrite = null;
        await coordinator.DeactivateAsync();
        Assert.Equal(ProcessPriority.BelowNormal, rig.Processes.Priorities[id]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExitedOrReusedPidRetiresOldRecordWithoutWrite(bool reuse)
    {
        var rig = new CoordinatorRig();
        await using var coordinator = rig.Coordinator;
        var old = rig.Processes.Add();
        await coordinator.ActivateAsync(CoordinatorRig.Profile());
        rig.Processes.Priorities.TryRemove(old, out _);
        if (reuse) rig.Processes.Add(creation: 200, priority: ProcessPriority.Normal);
        await coordinator.DeactivateAsync();
        Assert.Single(rig.Processes.Writes);
        Assert.Equal(0, coordinator.Snapshot.PriorityRestorations);
    }

    [Fact]
    public async Task InvalidIncomingDefinitionPreservesActiveSnapshotAndMonitor()
    {
        var rig = new CoordinatorRig();
        await using var coordinator = rig.Coordinator;
        var profile = CoordinatorRig.Profile();
        await coordinator.ActivateAsync(profile);
        var before = rig.Calls.Count;
        var rejected = await coordinator.ActivateAsync(profile with { Name = "" });
        Assert.Equal(TransitionOutcome.Invalid, rejected.Outcome);
        Assert.Same(profile, coordinator.Snapshot.ActiveProfile);
        Assert.Equal(before, rig.Calls.Count);
        rig.Processes.Add();
        rig.Clock.Advance(TimeSpan.FromSeconds(2));
        await CoordinatorRig.UntilAsync(() => rig.Processes.Writes.Count == 1);
    }

    [Fact]
    public async Task ActivationOrdersPowerCloseLaunchPriorityAndNeverClosesOnExit()
    {
        var rig = new CoordinatorRig();
        await using var coordinator = rig.Coordinator;
        rig.Processes.Add();
        coordinator.DisableAutomaticClosing = false;
        var profile = CoordinatorRig.Profile(plan: Guid.NewGuid(), priority: null, action: ActivationAction.Close) with
        {
            AllowsClosing = true,
            Rules = [
                new(@"C:\Apps\sample.exe", ActivationAction.Close),
                new(@"C:\Apps\launch.exe", ActivationAction.Launch)]
        };
        await coordinator.ActivateAsync(profile);
        var calls = rig.Calls.ToArray();
        Assert.True(Array.IndexOf(calls, "power:" + profile.PowerPlanId) < Array.IndexOf(calls, "close"));
        Assert.True(Array.IndexOf(calls, "close") < Array.IndexOf(calls, "launch"));
        await coordinator.ExitAsync();
        Assert.Equal(1, rig.Calls.Count(c => c == "close"));
        Assert.Equal(CoordinatorStatus.Exited, coordinator.Snapshot.Status);
        Assert.Equal(TransitionOutcome.Closed, (await coordinator.ActivateAsync(profile)).Outcome);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task CoordinatorEnforcesBothClosingControls(bool allows, bool veto)
    {
        var rig = new CoordinatorRig();
        await using var coordinator = rig.Coordinator;
        rig.Processes.Add();
        coordinator.DisableAutomaticClosing = veto;
        await coordinator.ActivateAsync(CoordinatorRig.Profile(action: ActivationAction.Close) with { AllowsClosing = allows });
        Assert.DoesNotContain("close", rig.Calls);
    }

    [Fact]
    public async Task RuntimeFailureStillSelectsProfileAndRunsIndependentPriorities()
    {
        var rig = new CoordinatorRig();
        await using var coordinator = rig.Coordinator;
        var id = rig.Processes.Add();
        rig.Launcher.Outcome = OperationOutcome.Failed;
        var profile = CoordinatorRig.Profile(action: ActivationAction.Launch);
        await coordinator.ActivateAsync(profile);
        Assert.Same(profile, coordinator.Snapshot.ActiveProfile);
        Assert.Equal(CoordinatorStatus.ActiveWithWarnings, coordinator.Snapshot.Status);
        Assert.Equal(ProcessPriority.AboveNormal, rig.Processes.Priorities[id]);
    }

    [Fact]
    public async Task MissingDestinationDoesNotOwnPowerOrOverwriteLaterExternalChange()
    {
        var rig = new CoordinatorRig();
        await using var coordinator = rig.Coordinator;
        var destination = Guid.NewGuid();
        rig.Power.Unavailable.Add(destination);
        await coordinator.ActivateAsync(CoordinatorRig.Profile(plan: destination, priority: null));
        Assert.Equal(CoordinatorStatus.ActiveWithWarnings, coordinator.Snapshot.Status);
        Assert.False(coordinator.Snapshot.PowerRestorationOwned);
        var external = rig.Power.Current = Guid.NewGuid();
        await coordinator.DeactivateAsync();
        Assert.Equal(external, rig.Power.Current);
        Assert.Single(rig.Power.Writes);
    }

    [Fact]
    public async Task ExitReportsIncompleteRestorationWithoutClaimingSuccess()
    {
        var rig = new CoordinatorRig();
        var coordinator = rig.Coordinator;
        var id = rig.Processes.Add();
        await coordinator.ActivateAsync(CoordinatorRig.Profile());
        rig.Processes.Denied[id] = 0;
        var result = await coordinator.ExitAsync();
        Assert.Equal(TransitionOutcome.Incomplete, result.Outcome);
        Assert.True(result.Snapshot.CleanupIncomplete);
        Assert.Equal(1, result.Snapshot.PendingPriorityRestorations);
        Assert.Equal(CoordinatorStatus.Exited, result.Snapshot.Status);
        Assert.Same(await coordinator.ExitAsync(), result);
    }

    [Fact]
    public async Task AlreadyMatchingPriorityDoesNotAcquireRestorationOwnership()
    {
        var rig = new CoordinatorRig();
        await using var coordinator = rig.Coordinator;
        var id = rig.Processes.Add(priority: ProcessPriority.AboveNormal);
        await coordinator.ActivateAsync(CoordinatorRig.Profile());
        Assert.Equal(0, coordinator.Snapshot.PriorityRestorations);
        rig.Processes.Priorities[id] = ProcessPriority.Normal;
        await coordinator.DeactivateAsync();
        Assert.Equal(ProcessPriority.Normal, rig.Processes.Priorities[id]);
    }

    [Fact]
    public async Task CancellationBeforeTransitionPreservesOldActiveState()
    {
        var rig = new CoordinatorRig();
        await using var coordinator = rig.Coordinator;
        var original = CoordinatorRig.Profile();
        await coordinator.ActivateAsync(original);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Equal(TransitionOutcome.Cancelled, (await coordinator.ActivateAsync(CoordinatorRig.Profile("Other"), cancellation.Token)).Outcome);
        Assert.Same(original, coordinator.Snapshot.ActiveProfile);
        Assert.False(coordinator.Snapshot.IsBusy);
    }

    [Fact]
    public async Task FreshCoordinatorHasNoRestorationReplayAndCapturesCurrentPower()
    {
        var rig = new CoordinatorRig();
        await using var previousSession = rig.Coordinator;
        var current = Guid.NewGuid();
        await previousSession.ActivateAsync(CoordinatorRig.Profile(plan: current, priority: null));
        var calls = rig.Calls.Count;
        await using var fresh = new ProfileCoordinator(rig.Power, rig.Processes, rig.Launcher, rig.Clock);
        Assert.Equal(calls, rig.Calls.Count);
        Assert.Equal(CoordinatorStatus.Inactive, fresh.Snapshot.Status);
        Assert.Equal(0, fresh.Snapshot.PriorityRestorations);
        Assert.False(fresh.Snapshot.PowerRestorationOwned);
        await fresh.ActivateAsync(CoordinatorRig.Profile(plan: Guid.NewGuid(), priority: null));
        await fresh.DeactivateAsync();
        Assert.Equal(current, rig.Power.Current);
    }
}
