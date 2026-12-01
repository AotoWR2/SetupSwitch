using SetupSwitch.Core;

namespace SetupSwitch.Tests;

internal sealed class FakePowerPlans : IPowerPlans
{
    public Guid? ActivePlan { get; set; } = Guid.NewGuid();
    public List<Guid> Writes { get; } = [];

    public Task<PowerPlanReadResult> ReadActiveAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new PowerPlanReadResult(ActivePlan, new(
            ActivePlan is null ? OperationOutcome.Failed : OperationOutcome.Succeeded,
            "Read power plan", "Test plan", ActivePlan is null ? "Capture failed." : "Captured.")));
    }

    public Task<OperationResult> SetActiveAsync(Guid planId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Writes.Add(planId);
        ActivePlan = planId;
        return Task.FromResult(new OperationResult(OperationOutcome.Succeeded, "Set power plan", "Test plan", "Applied."));
    }
}
