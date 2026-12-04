using System.Collections.Immutable;
using SetupSwitch.Core;

namespace SetupSwitch.App.ViewModels;

public sealed partial class MainViewModel
{
    private async Task SaveAllProfilesAsync()
    {
        IsWorking = true;
        var reservations = new List<HotkeyBindings.Change>();
        try
        {
            var edits = profileDrafts.Values.Where(d => d.IsDirty || !library.Profiles.Any(p => p.Id == d.Id))
                .Select(d => d.ToProfile()).ToDictionary(p => p.Id);
            var proposed = library with { Profiles = Profiles.Select(row =>
                edits.GetValueOrDefault(row.Profile.Id) ?? library.Profiles.First(p => p.Id == row.Profile.Id)).ToImmutableArray() };
            var validation = ConfigurationValidator.Validate(proposed);
            if (!validation.IsValid) { Message = string.Join(" ", validation.Issues.Select(i => i.Message)); return; }
            foreach (var profile in edits.Values)
            {
                if (hotkeys is null)
                {
                    if (profile.Hotkey is not null) { Message = "Shortcut registration is unavailable. No profiles were saved."; return; }
                    continue;
                }
                var change = hotkeys.Prepare(profile.Id, profile.Hotkey, out var error);
                if (change is null) { Message = $"{profile.Name}: {error} No profiles were saved; all drafts are retained."; return; }
                reservations.Add(change);
            }
            if (edits.Count > 0 && !await PersistAsync(proposed)) return;
            foreach (var reservation in reservations) reservation.Commit();
            profileDrafts.Clear();
            ReplaceProfiles(selected?.Profile.Id);
            Page = "Overview";
            Message = "All profile drafts saved. Active profiles keep their current snapshot until reactivation.";
        }
        finally
        {
            foreach (var reservation in reservations) reservation.Dispose();
            IsWorking = false; Notify(nameof(HotkeyStatus));
        }
    }

    public async Task MoveProfileAsync(Guid source, Guid target)
    {
        if (!CanEdit || Page != "Overview" || source == target || HasUnsavedProfiles) return;
        var items = library.Profiles.ToList();
        var from = items.FindIndex(p => p.Id == source);
        var to = items.FindIndex(p => p.Id == target);
        if (from < 0 || to < 0) return;
        var item = items[from]; items.RemoveAt(from); items.Insert(to, item);
        IsWorking = true;
        try
        {
            if (!await PersistAsync(library with { Profiles = [.. items] })) return;
            ReplaceProfiles(source);
            Message = "Profile order saved.";
        }
        finally { IsWorking = false; }
    }
}
