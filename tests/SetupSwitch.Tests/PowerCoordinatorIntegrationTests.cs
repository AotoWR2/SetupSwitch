using SetupSwitch.Core;
using SetupSwitch.Windows;

namespace SetupSwitch.Tests;

[Collection("Native helpers")]
[Trait("Category", "OSChanging")]
[Trait("Feature", "Power")]
public sealed class PowerCoordinatorIntegrationTests
{
    [PowerIntegrationFact]
    public async Task NativeCoordinatorRetainsPowerBaselineAcrossSwitchReapplyUnchangedAndExit()
    {
        var plans = new WindowsPowerPlans();
        var original = await plans.ReadActiveAsync(default);
        Assert.NotNull(original.PlanId);
        var available = await plans.EnumerateAsync(default);
        Assert.Equal(OperationOutcome.Succeeded, available.Result.Outcome);
        var destination = available.Plans.FirstOrDefault(p => p.Id != original.PlanId);
        Assert.NotNull(destination);
        var calls = new System.Collections.Concurrent.ConcurrentQueue<string>();
        await using var coordinator = new ProfileCoordinator(plans,
            new WindowsProcesses(new FakeProcessAccess()), new FakeCoordinatorLauncher(calls));
        var first = Profile.Create("Power A") with { PowerPlanId = destination.Id };
        var second = Profile.Create("Power B") with { PowerPlanId = original.PlanId };
        var unchanged = Profile.Create("Power unchanged");
        try
        {
            // Return to A before Unchanged so losing the original baseline is observable.
            foreach (var profile in new[] { first, second, first, first, unchanged })
            {
                Assert.Equal(TransitionOutcome.Completed, (await coordinator.ActivateAsync(profile)).Outcome);
                Assert.Equal(profile.PowerPlanId ?? destination.Id, (await plans.ReadActiveAsync(default)).PlanId);
            }
            await coordinator.DeactivateAsync();
            Assert.Equal(original.PlanId, (await plans.ReadActiveAsync(default)).PlanId);
            Assert.False(coordinator.Snapshot.CleanupIncomplete);
            Assert.Equal(TransitionOutcome.Completed, (await coordinator.ActivateAsync(first)).Outcome);
            await coordinator.ExitAsync();
            Assert.Equal(original.PlanId, (await plans.ReadActiveAsync(default)).PlanId);
            Assert.False(coordinator.Snapshot.CleanupIncomplete);
            Assert.DoesNotContain(calls, call => call.StartsWith("launch", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            // Independent fallback restores the host even if an assertion fails mid-transition.
            try { await coordinator.ExitAsync(); }
            finally
            {
                Assert.Equal(OperationOutcome.Succeeded, (await plans.SetActiveAsync(original.PlanId.Value, default)).Outcome);
                Assert.Equal(original.PlanId, (await plans.ReadActiveAsync(default)).PlanId);
            }
        }
    }
}
