namespace SetupSwitch.Core;

public sealed record PowerPlanReadResult(Guid? PlanId, OperationResult Result);

// Capture failure must carry no baseline. The coordinator owns baseline retention.
public interface IPowerPlans
{
    Task<PowerPlanReadResult> ReadActiveAsync(CancellationToken cancellationToken);
    Task<OperationResult> SetActiveAsync(Guid planId, CancellationToken cancellationToken);
}
