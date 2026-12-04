using System.Collections.Immutable;

namespace SetupSwitch.Core;

public enum ActivationAction { None, Launch, Close }
public enum ProcessPriority { Idle, BelowNormal, Normal, AboveNormal }
public enum OperationOutcome { Succeeded, Skipped, Warning, Failed }
public sealed record OperationResult(OperationOutcome Outcome, string Action, string Target, string Reason);
public readonly record struct ProcessIdentity(int Pid, long CreationTime);

// Runtime identities and restoration records are deliberately absent from Configuration.
public sealed record ApplicationRule(string ExecutablePath, ActivationAction Action,
    string Arguments = "", string? WorkingDirectory = null, ProcessPriority? Priority = null)
{
    public string? TargetDisplayPath { get; init; }
}
public sealed record Profile(Guid Id, string Name, string IconId, string AccentColor,
    Guid? PowerPlanId, bool AllowsClosing, ImmutableArray<ApplicationRule> Rules, string? Hotkey = null)
{
    public static Profile Create(string name) => new(Guid.NewGuid(), name, "profile", "#6366F1",
        null, false, []);
}
public sealed record Settings(int Version = 1, bool StartupEnabled = false,
    Guid? DefaultProfileId = null, bool DisableAutomaticClosing = true, DisplayActivationRule? DisplayRule = null)
{
    public ImmutableArray<DisplayActivationRule> AdditionalDisplayRules { get; init; } = [];
    public ImmutableArray<DisplayActivationRule> GetDisplayRules() => DisplayRule is null ? AdditionalDisplayRules : [DisplayRule, .. AdditionalDisplayRules];
}
public sealed record Configuration(int SchemaVersion, Settings Settings, ImmutableArray<Profile> Profiles)
{
    public static Configuration Empty => new(1, new Settings(), []);
}
public sealed record ValidationIssue(string Location, string Message, bool IsWarning = false);
public sealed record ValidationResult(ImmutableArray<ValidationIssue> Issues)
{
    public bool IsValid => Issues.All(issue => issue.IsWarning);
}
