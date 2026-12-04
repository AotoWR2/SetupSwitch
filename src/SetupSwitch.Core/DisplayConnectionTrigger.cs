using System.Collections.Immutable;

namespace SetupSwitch.Core;

public sealed record ConnectedDisplay(string DevicePath, string Name);
public sealed record DisplaySnapshot(ImmutableArray<ConnectedDisplay> Displays, OperationResult Result);
public interface IDisplayDiscovery
{
    Task<DisplaySnapshot> ReadAsync(CancellationToken cancellationToken);
}

public sealed record DisplayProfileMapping(Guid SourceProfileId, Guid TargetProfileId);
public sealed record DisplayActivationRule(string DevicePath, Guid ProfileId)
{
    // ProfileId is the existing rule's target, retained as the fallback for compatibility.
    public bool UseFallback { get; init; } = true;
    public bool FallbackIncludesInactive { get; init; } = true;
    public Guid? InactiveProfileId { get; init; }
    public ImmutableArray<DisplayProfileMapping> Mappings { get; init; } = [];

    public Guid? Resolve(Guid? activeProfileId)
    {
        if (Mappings.IsDefault) return null;
        if (activeProfileId is null) return InactiveProfileId ?? (UseFallback && FallbackIncludesInactive ? ProfileId : null);
        var matches = Mappings.Where(m => m.SourceProfileId == activeProfileId).ToArray();
        if (matches.Length > 1) return null;
        return matches.Length == 1 ? matches[0].TargetProfileId : UseFallback ? ProfileId : null;
    }

    public static bool Equivalent(DisplayActivationRule? a, DisplayActivationRule? b) =>
        ReferenceEquals(a, b) || a is not null && b is not null && a.DevicePath == b.DevicePath &&
        a.ProfileId == b.ProfileId && a.UseFallback == b.UseFallback && a.FallbackIncludesInactive == b.FallbackIncludesInactive && a.InactiveProfileId == b.InactiveProfileId &&
        !a.Mappings.IsDefault && !b.Mappings.IsDefault && a.Mappings.SequenceEqual(b.Mappings);

    public DisplayActivationRule? WithoutProfile(Guid id)
    {
        var remaining = this with { Mappings = Mappings.Where(m => m.SourceProfileId != id && m.TargetProfileId != id).ToImmutableArray(),
            ProfileId = ProfileId == id ? Guid.Empty : ProfileId, UseFallback = UseFallback && ProfileId != id,
            InactiveProfileId = InactiveProfileId == id ? null : InactiveProfileId };
        return !remaining.UseFallback && remaining.Mappings.IsEmpty && remaining.InactiveProfileId is null ? null : remaining;
    }
}

// Pure edge detection; callers serialize observations and use a monotonic elapsed time.
// A returned ID is a one-shot request, never a queue or a direct platform operation.
public sealed class DisplayConnectionTrigger
{
    public static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(2);
    private DisplayActivationRule? rule;
    private bool? stable, candidate;
    private TimeSpan candidateSince, lastObservation;

    public void Reset()
    {
        rule = null;
        stable = candidate = null;
        lastObservation = default;
    }

    public Guid? Observe(DisplayActivationRule? configured, DisplaySnapshot snapshot, TimeSpan elapsed,
        Guid? activeProfileId, bool busy)
    {
        if (configured is null || string.IsNullOrWhiteSpace(configured.DevicePath))
        { Reset(); return null; }
        if (!DisplayActivationRule.Equivalent(configured, rule) || elapsed < lastObservation)
        { Reset(); rule = configured; }
        lastObservation = elapsed;
        if (snapshot.Result.Outcome != OperationOutcome.Succeeded || snapshot.Displays.IsDefault)
        { stable = candidate = null; return null; }
        var matches = snapshot.Displays.Count(d => string.Equals(d.DevicePath, configured.DevicePath, StringComparison.OrdinalIgnoreCase));
        if (matches > 1) { stable = candidate = null; return null; }
        var present = matches == 1;
        if (candidate != present)
        { candidate = present; candidateSince = elapsed; return null; }
        if (elapsed - candidateSince < SettleTime) return null;
        if (stable is null) { stable = present; return null; } // Initial baseline never activates.
        if (stable == present) return null;
        stable = present; // Consume the edge even if activation is busy or already active.
        var target = configured.Resolve(activeProfileId);
        return present && !busy && target != Guid.Empty && target != activeProfileId ? target : null;
    }
}
