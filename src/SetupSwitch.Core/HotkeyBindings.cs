namespace SetupSwitch.Core;

public interface IHotkeyRegistration
{
    OperationResult Register(int id, string hotkey);
    OperationResult Unregister(int id);
}

/// <summary>UI-thread-owned bindings. Reserve a replacement before persistence; commit only after saving.</summary>
public sealed class HotkeyBindings(IHotkeyRegistration platform) : IDisposable
{
    internal sealed record Binding(int Id, string Hotkey);
    private readonly Dictionary<Guid, Binding> active = [];
    private readonly HashSet<int> owned = [];
    private readonly Dictionary<Guid, string> failures = [];
    private int nextId;
    private bool disposed;
    private string? cleanupWarning;
    public bool HasWarnings => cleanupWarning is not null || failures.Count > 0;
    public string Status => string.Join(" ", new[] { $"{active.Count} registered shortcuts.", cleanupWarning }
        .Concat(failures.Values).Where(s => s is not null));

    public Guid? Resolve(int id)
    {
        if (disposed) return null;
        foreach (var pair in active) if (pair.Value.Id == id) return pair.Key;
        return null;
    }

    public Change? Prepare(Guid profileId, string? hotkey, out string? error)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        error = null;
        var normalized = hotkey is null ? null : ConfigurationValidator.NormalizeHotkey(hotkey);
        if (hotkey is not null && normalized is null) { error = "Invalid or reserved shortcut."; return null; }
        active.TryGetValue(profileId, out var previous);
        if (previous?.Hotkey == normalized) return new(this, profileId, previous, previous);
        Binding? replacement = null;
        if (normalized is not null)
        {
            if (active.Any(p => p.Key != profileId && p.Value.Hotkey == normalized))
            { error = "Another profile already uses this shortcut."; return null; }
            // Never reuse IDs: queued messages for deleted/replaced bindings must stay inert.
            if (nextId >= 0xBFFF) { error = "Shortcut registration limit reached. Exit and restart SetupSwitch."; return null; }
            var id = ++nextId;
            var result = platform.Register(id, normalized);
            if (result.Outcome != OperationOutcome.Succeeded) { error = result.Reason; return null; }
            owned.Add(id);
            replacement = new(id, normalized);
        }
        return new(this, profileId, previous, replacement);
    }

    public void Load(IEnumerable<Profile> profiles)
    {
        Clear();
        foreach (var profile in profiles.Where(p => p.Hotkey is not null))
        {
            using var change = Prepare(profile.Id, profile.Hotkey, out var error);
            if (change is null) failures[profile.Id] = $"{profile.Name}: {error}";
            else change.Commit();
        }
    }

    public void Remove(Guid profileId)
    {
        if (active.Remove(profileId, out var binding)) Release(binding.Id);
        failures.Remove(profileId);
    }
    private void Release(int id)
    {
        if (!owned.Contains(id)) return;
        var result = platform.Unregister(id);
        if (result.Outcome == OperationOutcome.Succeeded) owned.Remove(id);
        else cleanupWarning = "A shortcut could not be released. Its activation is disabled; exit to release its window registration.";
    }
    public void Clear()
    {
        active.Clear(); failures.Clear(); cleanupWarning = null;
        foreach (var id in owned.ToArray()) Release(id);
    }
    public void Dispose() { if (disposed) return; Clear(); disposed = true; }

    public sealed class Change : IDisposable
    {
        private readonly HotkeyBindings owner;
        private readonly Guid profileId;
        private readonly Binding? previous, replacement;
        private bool finished;
        internal Change(HotkeyBindings owner, Guid profileId, Binding? previous, Binding? replacement)
        { this.owner = owner; this.profileId = profileId; this.previous = previous; this.replacement = replacement; }
        public void Commit()
        {
            if (finished) throw new InvalidOperationException("Shortcut change has already finished.");
            finished = true;
            if (owner.disposed) return; // Shutdown already released the reservation.
            owner.active.Remove(profileId);
            if (replacement is not null) owner.active[profileId] = replacement;
            owner.failures.Remove(profileId);
            if (previous is not null && previous != replacement) owner.Release(previous.Id);
        }
        public void Dispose()
        {
            if (finished) return;
            finished = true;
            if (replacement is not null && replacement != previous) owner.Release(replacement.Id);
        }
    }
}
