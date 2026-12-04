using System.Collections.ObjectModel;
using System.Collections.Immutable;
using SetupSwitch.Core;
using SetupSwitch.App.Services;

namespace SetupSwitch.App.ViewModels;

public sealed partial class MainViewModel
{
    private readonly IDisplayDiscovery? displayDiscovery;
    private readonly DisplayHistoryStore displayHistory;
    private int historyRefreshes = 3;
    private string displayHistoryStatus = "Known displays are stored locally, including disconnected devices.";
    private readonly DisplayRuleSet displayTrigger = new();
    private bool readingDisplay;
    private DisplayMappingDraft? selectedDisplayMapping;
    private string displayStatus = "No automatic display mapping is running.";
    private TimeSpan? lastDisplayRead;
    private int displayGeneration;
    public ObservableCollection<DisplayChoice> Displays { get; } = [];
    public ObservableCollection<ApplicationDisplayChoice> ApplicationDisplays { get; } = [new(null, "Unchanged")];
    public ObservableCollection<DisplaySourceChoice> DisplaySources { get; } = [];
    public string DisplayHistoryStatus { get => displayHistoryStatus; private set => Set(ref displayHistoryStatus, value); }
    public void NotifyDisplayConnectionsChanged() => historyRefreshes = 3;
    public UiCommand RefreshDisplaysCommand { get; }
    public UiCommand AddDisplayMappingCommand { get; }
    public UiCommand RemoveDisplayMappingCommand { get; }
    public ObservableCollection<DisplayMappingDraft> DisplayMappings { get; } = [];
    public DisplayMappingDraft? SelectedDisplayMapping { get => selectedDisplayMapping; set { Set(ref selectedDisplayMapping, value); RefreshCommands(); } }
    public string DisplayStatus { get => displayStatus; private set => Set(ref displayStatus, value); }
    private ImmutableArray<(string? Source, Guid? Target, string? Device)> SavedDisplayDraft = [];
    private ImmutableArray<(string? Source, Guid? Target, string? Device)> DisplayDraftSignature =>
        DisplayMappings.Select(m => (m.SourceKey, m.TargetProfileId, m.DevicePath)).ToImmutableArray();
    private bool DisplayDraftDirty => !DisplayDraftSignature.SequenceEqual(SavedDisplayDraft);

    private ImmutableArray<DisplayActivationRule> BuildDisplayRules()
    {
        if (DisplayMappings.Any(m => string.IsNullOrWhiteSpace(m.DevicePath) || m.SourceKey is null || m.TargetProfileId is null))
            throw new ArgumentException("Choose a current profile condition, target profile and monitor for every mapping.");
        var rules = ImmutableArray.CreateBuilder<DisplayActivationRule>();
        foreach (var group in DisplayMappings.GroupBy(m => m.DevicePath!, StringComparer.OrdinalIgnoreCase))
        {
            if (group.Select(m => m.SourceKey).Distinct(StringComparer.OrdinalIgnoreCase).Count() != group.Count())
                throw new ArgumentException("Only one mapping per current-profile condition and monitor is allowed.");
            var fallback = group.FirstOrDefault(m => m.SourceKey == DisplayMappingDraft.Other);
            var inactive = group.FirstOrDefault(m => m.SourceKey == DisplayMappingDraft.Inactive);
            var mappings = group.Where(m => m.SourceKey != DisplayMappingDraft.Other && m.SourceKey != DisplayMappingDraft.Inactive)
                .Select(m => new DisplayProfileMapping(Guid.TryParse(m.SourceKey, out var id) ? id : Guid.Empty, m.TargetProfileId!.Value)).ToImmutableArray();
            rules.Add(new(group.Key, fallback?.TargetProfileId ?? Guid.Empty)
            {
                UseFallback = fallback is not null, FallbackIncludesInactive = false,
                InactiveProfileId = inactive?.TargetProfileId, Mappings = mappings
            });
        }
        return rules.ToImmutable();
    }

    private void AddDisplayMapping(DisplayMappingDraft? draft = null)
    {
        draft ??= new();
        draft.PropertyChanged += (_, _) => Notify(nameof(SettingsNotice));
        DisplayMappings.Add(draft);
        SelectedDisplayMapping = draft;
        Notify(nameof(SettingsNotice));
    }

    private void RefreshDisplaySources()
    {
        // Stable keys and in-place updates keep ComboBox selections across profile edits.
        var choices = library.Profiles.Select(p => new DisplaySourceChoice(p.Id.ToString(), p.Name))
            .Concat([new(DisplayMappingDraft.Other, "Every other active profile"), new(DisplayMappingDraft.Inactive, "No profile active")]);
        foreach (var choice in choices)
        {
            var existing = DisplaySources.FirstOrDefault(c => c.Key == choice.Key);
            if (existing is null) DisplaySources.Add(choice); else existing.Name = choice.Name;
        }
        foreach (var obsolete in DisplaySources.Where(c => c.Key != DisplayMappingDraft.Other && c.Key != DisplayMappingDraft.Inactive &&
            !library.Profiles.Any(p => p.Id.ToString() == c.Key)).ToArray()) DisplaySources.Remove(obsolete);
    }

    private void LoadDisplayRule()
    {
        ResetDisplayTrigger();
        DisplayMappings.Clear(); SelectedDisplayMapping = null;
        RefreshDisplaySources();
        foreach (var saved in library.Settings.GetDisplayRules())
        {
            foreach (var mapping in saved.Mappings)
                AddDisplayMapping(new() { DevicePath = saved.DevicePath, SourceProfileId = mapping.SourceProfileId, TargetProfileId = mapping.TargetProfileId });
            if (saved.UseFallback)
                AddDisplayMapping(new() { DevicePath = saved.DevicePath, SourceKey = DisplayMappingDraft.Other, TargetProfileId = saved.ProfileId });
            var inactive = saved.InactiveProfileId ?? (saved.UseFallback && saved.FallbackIncludesInactive ? saved.ProfileId : (Guid?)null);
            if (inactive is not null)
                AddDisplayMapping(new() { DevicePath = saved.DevicePath, SourceKey = DisplayMappingDraft.Inactive, TargetProfileId = inactive });
            if (!Displays.Any(d => d.DevicePath == saved.DevicePath)) Displays.Add(new(saved.DevicePath, "Saved display", null));
        }
        SavedDisplayDraft = DisplayDraftSignature;
        Notify(nameof(SettingsNotice));
    }

    public void ResetDisplayTrigger()
    {
        displayGeneration++;
        displayTrigger.Reset();
        lastDisplayRead = null;
    }

    private async Task RefreshDisplaysAsync()
    {
        if (displayDiscovery is null || readingDisplay) return;
        readingDisplay = true;
        IsWorking = true;
        try
        {
            var snapshot = await displayDiscovery.ReadAsync(lifetimeToken);
            lifetimeToken.ThrowIfCancellationRequested();
            // Manual reads share the same uncertainty boundary as background observations.
            if (snapshot.Result.Outcome != OperationOutcome.Succeeded) ResetDisplayTrigger();
            DisplayStatus = snapshot.Result.Reason;
            await RememberDisplaysAsync(snapshot);
        }
        catch (OperationCanceledException) when (lifetimeToken.IsCancellationRequested) { }
        catch
        {
            ResetDisplayTrigger();
            throw; // The command reports the failure; never retain a pending arrival across it.
        }
        finally { readingDisplay = false; IsWorking = false; }
    }

    private async Task RememberDisplaysAsync(DisplaySnapshot snapshot)
    {
        if (snapshot.Result.Outcome != OperationOutcome.Succeeded)
        {
            var selections = DisplayMappings.Select(m => (Row: m, Path: m.DevicePath)).ToArray();
            for (var i = 0; i < Displays.Count; i++)
                if (Displays[i].IsConnected is not null) Displays[i] = Displays[i] with { IsConnected = null };
            foreach (var selection in selections) selection.Row.DevicePath = selection.Path;
            return;
        }
        var history = await displayHistory.RememberAsync(snapshot.Displays, lifetimeToken);
        lifetimeToken.ThrowIfCancellationRequested();
        PublishDisplayChoices(history, snapshot);
    }

    private void PublishDisplayChoices(DisplayHistoryResult history, DisplaySnapshot? snapshot)
    {
        var selections = DisplayMappings.Select(m => (Row: m, Path: m.DevicePath)).ToArray();
        var known = history.Displays.ToDictionary(d => d.DevicePath, StringComparer.OrdinalIgnoreCase);
        if (snapshot is not null) foreach (var display in snapshot.Displays) known[display.DevicePath] = display;
        var choices = known.Values.Select(d => new DisplayChoice(d.DevicePath, d.Name, snapshot is null ? null :
            snapshot.Displays.Any(active => string.Equals(active.DevicePath, d.DevicePath, StringComparison.OrdinalIgnoreCase))))
            .OrderBy(d => d.Name).ThenBy(d => d.DevicePath).ToList();
        foreach (var path in DisplayMappings.Select(m => m.DevicePath).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
            if (!choices.Any(d => string.Equals(d.DevicePath, path, StringComparison.OrdinalIgnoreCase)))
                choices.Add(new(path, "Saved display", snapshot is null ? null : false));
        if (!Displays.SequenceEqual(choices))
        {
            Displays.Clear();
            foreach (var choice in choices) Displays.Add(choice);
            foreach (var selection in selections) selection.Row.DevicePath = selection.Path;
        }
        // Append/update choices in place: rebuilding a ComboBox source can clear saved selections.
        foreach (var choice in choices)
        {
            var existing = ApplicationDisplays.FirstOrDefault(d => string.Equals(d.DevicePath, choice.DevicePath, StringComparison.OrdinalIgnoreCase));
            if (existing is null) ApplicationDisplays.Add(new(choice.DevicePath, choice.Label));
            else existing.Name = choice.Label;
        }
        DisplayHistoryStatus = history.Error ?? $"{history.Displays.Length} known displays stored locally. Disconnected displays stay available.";
    }

    // Called on the dispatcher with monotonic time. Reads occur on the native adapter's worker.
    public async Task CheckDisplayConnectionAsync(TimeSpan elapsed)
    {
        if (readingDisplay || !ready || shuttingDown) return;
        var saved = library.Settings.GetDisplayRules();
        if (displayDiscovery is null) return;
        if ((RecoveryRequired || saved.IsEmpty) && historyRefreshes == 0)
        {
            DisplayStatus = RecoveryRequired ? "Automatic activation is disabled during configuration recovery." : "No automatic display rule is running.";
            return;
        }
        if (lastDisplayRead is { } previous)
        {
            if (elapsed - previous < TimeSpan.FromSeconds(1)) return;
            // Resume or a long observation gap must establish a new baseline, not infer an arrival.
            if (elapsed - previous > TimeSpan.FromSeconds(10)) ResetDisplayTrigger();
        }
        lastDisplayRead = elapsed;
        if (historyRefreshes > 0) historyRefreshes--;
        var generation = displayGeneration;
        readingDisplay = true;
        try
        {
            var snapshot = await displayDiscovery.ReadAsync(lifetimeToken);
            if (shuttingDown || generation != displayGeneration || !DisplayRuleSet.Equivalent(saved, library.Settings.GetDisplayRules())) return;
            await RememberDisplaysAsync(snapshot);
            if (shuttingDown || generation != displayGeneration || !DisplayRuleSet.Equivalent(saved, library.Settings.GetDisplayRules())) return;
            if (RecoveryRequired || saved.IsEmpty)
            {
                displayTrigger.Reset();
                DisplayStatus = snapshot.Result.Outcome == OperationOutcome.Succeeded ? "No automatic display rule is running." : snapshot.Result.Reason;
                return;
            }
            var request = displayTrigger.Observe(saved, snapshot, elapsed, coordinator.Snapshot.ActiveProfile?.Id,
                !CanActivateSavedProfile);
            DisplayStatus = snapshot.Result.Outcome == OperationOutcome.Succeeded
                ? "Saved rule is watching for a stable new display connection. Disconnecting does nothing."
                : snapshot.Result.Reason;
            if (request.Conflict)
            {
                DisplayStatus = "Several displays requested different profiles at once. No profile was activated; choose one manually.";
                var warning = new ActivityEntry(DateTimeOffset.Now, "Display rules", "Automatic activation", "Multiple displays", "Warning", DisplayStatus);
                Activity.Insert(0, warning);
                if (Activity.Count > 1000) Activity.RemoveAt(Activity.Count - 1);
                var error = await log.AppendAsync([warning]);
                if (error is not null) DisplayStatus = error;
                return;
            }
            if (request.ProfileId is not { } id) return;
            await ActivateSavedProfileAsync(id);
            var entry = new ActivityEntry(DateTimeOffset.Now, library.Profiles.FirstOrDefault(p => p.Id == id)?.Name ?? "Display rule",
                "Automatic activation", "Selected display", "Requested", "Stable display arrival requested the saved profile. See activation results.");
            Activity.Insert(0, entry);
            if (Activity.Count > 1000) Activity.RemoveAt(Activity.Count - 1);
            var logError = await log.AppendAsync([entry]);
            if (logError is not null) DisplayStatus = logError;
        }
        catch (OperationCanceledException) when (lifetimeToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            ResetDisplayTrigger();
            DisplayStatus = $"Display rule could not finish ({ex.GetType().Name}); waiting for a fresh baseline.";
        }
        finally { readingDisplay = false; }
    }
}

public sealed class ApplicationDisplayChoice(string? devicePath, string name) : ObservableObject
{
    private string name = name;
    public string? DevicePath { get; } = devicePath;
    public string Name { get => name; set => Set(ref name, value); }
}

public sealed class DisplaySourceChoice(string key, string name) : ObservableObject
{
    private string name = name;
    public string Key { get; } = key;
    public string Name { get => name; set => Set(ref name, value); }
}

public sealed class DisplayMappingDraft : ObservableObject
{
    public const string Other = "other";
    public const string Inactive = "inactive";
    private string? sourceKey, devicePath;
    private Guid? targetProfileId;
    public string? SourceKey { get => sourceKey; set { if (Set(ref sourceKey, value)) Notify(nameof(SourceProfileId)); } }
    public Guid? SourceProfileId { get => Guid.TryParse(sourceKey, out var id) ? id : null; set => SourceKey = value?.ToString(); }
    public Guid? TargetProfileId { get => targetProfileId; set => Set(ref targetProfileId, value); }
    public string? DevicePath { get => devicePath; set => Set(ref devicePath, value); }
}

public sealed record DisplayChoice(string DevicePath, string Name, bool? IsConnected)
{
    public string Label => Name + (IsConnected is true ? " · Connected" : IsConnected is false ? " · Not connected" : " · Connection not checked");
}
