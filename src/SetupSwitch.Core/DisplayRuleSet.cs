using System.Collections.Immutable;

namespace SetupSwitch.Core;

public sealed record DisplayRuleDecision(Guid? ProfileId, bool Conflict);

// Every display observes the same pre-transition active profile. Consume all edges before acting.
public sealed class DisplayRuleSet
{
    private readonly Dictionary<string, DisplayConnectionTrigger> triggers = new(StringComparer.OrdinalIgnoreCase);
    public void Reset() => triggers.Clear();
    public static bool Equivalent(ImmutableArray<DisplayActivationRule> a, ImmutableArray<DisplayActivationRule> b) =>
        !a.IsDefault && !b.IsDefault && a.Length == b.Length && a.Zip(b).All(pair => DisplayActivationRule.Equivalent(pair.First, pair.Second));

    public DisplayRuleDecision Observe(ImmutableArray<DisplayActivationRule> rules, DisplaySnapshot snapshot,
        TimeSpan elapsed, Guid? activeProfileId, bool busy)
    {
        foreach (var removed in triggers.Keys.Where(path => !rules.Any(r => string.Equals(r.DevicePath, path, StringComparison.OrdinalIgnoreCase))).ToArray())
            triggers.Remove(removed);
        var requests = new HashSet<Guid>();
        foreach (var rule in rules)
        {
            if (!triggers.TryGetValue(rule.DevicePath, out var trigger)) triggers[rule.DevicePath] = trigger = new();
            if (trigger.Observe(rule, snapshot, elapsed, activeProfileId, busy) is { } request) requests.Add(request);
        }
        return new(requests.Count == 1 ? requests.Single() : null, requests.Count > 1);
    }
}
