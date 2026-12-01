using System.ComponentModel;
using SetupSwitch.Core;
using SetupSwitch.Windows;

namespace SetupSwitch.Tests;

[Trait("Category", "Unit")]
public sealed class WindowsPowerPlanTests
{
    [Fact]
    public async Task CaptureFailureReturnsNoInventedBaselineAndDoesNotWrite()
    {
        var access = new Access { Failure = new Win32Exception(5) };
        var result = await new WindowsPowerPlans(access).ReadActiveAsync(default);
        Assert.Null(result.PlanId);
        Assert.Equal(OperationOutcome.Warning, result.Result.Outcome);
        Assert.Empty(access.Writes);
    }

    [Fact]
    public async Task OnlyExistingPlanIsSelectedAndMissingPlanHasNoFallback()
    {
        var access = new Access();
        var plans = new WindowsPowerPlans(access);
        Assert.Equal(OperationOutcome.Warning, (await plans.SetActiveAsync(Guid.NewGuid(), default)).Outcome);
        Assert.Empty(access.Writes);
        Assert.Equal(OperationOutcome.Succeeded, (await plans.SetActiveAsync(access.Plan.Id, default)).Outcome);
        Assert.Equal(access.Plan.Id, Assert.Single(access.Writes));
    }

    private sealed class Access : IPowerPlanAccess
    {
        public PowerPlan Plan { get; } = new(Guid.NewGuid(), "Test plan");
        public List<Guid> Writes { get; } = [];
        public Exception? Failure { get; set; }
        public IReadOnlyList<PowerPlan> Enumerate() => [Plan];
        public Guid ReadActive() => Failure is { } failure ? throw failure : Plan.Id;
        public void SetActive(Guid id) => Writes.Add(id);
    }
}
