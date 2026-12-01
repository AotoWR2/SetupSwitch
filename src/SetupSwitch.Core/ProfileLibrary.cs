namespace SetupSwitch.Core;

public sealed record LibraryEdit(Configuration Configuration, string? Notice = null);

// Pure edits return a new library; the caller persists before publishing it to the UI.
public static class ProfileLibrary
{
    public static LibraryEdit Save(Configuration library, Profile profile, Guid? activeProfileId = null)
    {
        var index = -1;
        for (var i = 0; i < library.Profiles.Length; i++)
            if (library.Profiles[i].Id == profile.Id) { index = i; break; }
        var updated = library with { Profiles = index < 0 ? library.Profiles.Add(profile) : library.Profiles.SetItem(index, profile) };
        EnsureValid(updated);
        return new(updated, activeProfileId == profile.Id ? "Changes apply on next activation." : null);
    }

    public static LibraryEdit Duplicate(Configuration library, Guid id, string name)
    {
        var source = library.Profiles.Single(p => p.Id == id);
        return Save(library, source with { Id = Guid.NewGuid(), Name = name, Hotkey = null });
    }

    public static LibraryEdit Delete(Configuration library, Guid id, Guid? activeProfileId = null)
    {
        if (id == activeProfileId) throw new InvalidOperationException("Deactivate the profile before deleting it.");
        var source = library.Profiles.Single(p => p.Id == id);
        var wasDefault = library.Settings.DefaultProfileId == id;
        var updated = library with
        {
            Profiles = library.Profiles.Remove(source),
            Settings = wasDefault ? library.Settings with { DefaultProfileId = null } : library.Settings
        };
        EnsureValid(updated);
        return new(updated, wasDefault ? "Default profile removed; startup will no longer activate a profile." : null);
    }

    internal static void EnsureValid(Configuration configuration)
    {
        if (!ConfigurationValidator.Validate(configuration).IsValid)
            throw new ArgumentException("Configuration failed structural validation.", nameof(configuration));
    }
}
