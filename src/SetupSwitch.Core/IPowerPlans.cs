namespace SetupSwitch.Core;

public sealed record PowerPlanReadResult(Guid? PlanId, OperationResult Result);

// No native implementation until Phase 2. Capture failure must carry no baseline.
public interface IPowerPlans
{
    Task<PowerPlanReadResult> ReadActiveAsync(CancellationToken cancellationToken);
    Task<OperationResult> SetActiveAsync(Guid planId, CancellationToken cancellationToken);
}
