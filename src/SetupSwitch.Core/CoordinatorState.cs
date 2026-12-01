using System.Collections.Immutable;

namespace SetupSwitch.Core;

public enum CoordinatorStatus { Inactive, Active, ActiveWithWarnings, InactiveRestorationPending, Exiting, Exited }
public enum TransitionOutcome { Completed, Busy, Invalid, Cancelled, Failed, Closed, TimedOut, Incomplete }
public sealed record CoordinatorSnapshot(CoordinatorStatus Status, Profile? ActiveProfile,
    bool IsBusy, int PriorityRestorations, bool PowerRestorationOwned, bool CleanupIncomplete,
    ImmutableArray<OperationResult> Results, int PendingPriorityRestorations = 0, bool PowerRestorationPending = false);
public sealed record TransitionResult(TransitionOutcome Outcome, CoordinatorSnapshot Snapshot,
    ImmutableArray<OperationResult> Results);
