using System.Collections.Immutable;
using System.Text.Json;

namespace SetupSwitch.Core;

public sealed record ProfileExport(int SchemaVersion, ImmutableArray<Profile> Profiles);

// Review data only. The caller must obtain confirmation before persisting ProposedConfiguration.
// Requested profiles retain their original shortcuts so the review can explain what is cleared.
public sealed record ProfileImportPreview(ImmutableArray<Profile> RequestedProfiles,
    Configuration ProposedConfiguration, ImmutableArray<ValidationIssue> Warnings);

public static class ProfileTransfer
{
    public static byte[] Export(ImmutableArray<Profile> profiles)
    {
        ProfileLibrary.EnsureValid(Configuration.Empty with { Profiles = profiles });
        return ConfigurationJson.SerializeDocument(new ProfileExport(1, profiles));
    }

    public static ProfileExport Parse(ReadOnlyMemory<byte> data)
    {
        var export = ConfigurationJson.DeserializeDocument<ProfileExport>(data);
        var validation = Validate(export);
        if (!validation.IsValid) throw new JsonException("Invalid profile export structure.");
        return export;
    }

    // A capped read also handles streams whose Length is unavailable or changes during reading.
    // File access belongs on a background task; this method never closes the caller's stream.
    public static async Task<ProfileExport> ReadAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        var buffer = new byte[ConfigurationValidator.MaxBytes + 1];
        var count = 0;
        while (count < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(count), cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            count += read;
        }
        cancellationToken.ThrowIfCancellationRequested();
        return Parse(buffer.AsMemory(0, count));
    }

    public static ProfileImportPreview PrepareImport(Configuration library, ProfileExport export)
    {
        ProfileLibrary.EnsureValid(library);
        var validation = Validate(export);
        if (!validation.IsValid) throw new ArgumentException("Invalid profile export structure.", nameof(export));
        if (library.Profiles.Length + export.Profiles.Length > 100)
            throw new ArgumentException("Import would exceed the 100-profile library limit.", nameof(export));

        var profiles = library.Profiles.ToBuilder();
        var names = library.Profiles.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ids = library.Profiles.Select(p => p.Id).Concat(export.Profiles.Select(p => p.Id)).ToHashSet();
        foreach (var requested in export.Profiles)
        {
            var name = requested.Name;
            for (var copy = 1; !names.Add(name); copy++)
            {
                var suffix = copy == 1 ? " (imported)" : $" (imported {copy})";
                var length = Math.Min(requested.Name.Length, 80 - suffix.Length);
                // Avoid splitting a UTF-16 surrogate pair when making room for the suffix.
                if (length > 0 && char.IsHighSurrogate(requested.Name[length - 1])) length--;
                name = requested.Name[..length] + suffix;
            }
            Guid id;
            do { id = Guid.NewGuid(); } while (!ids.Add(id));
            profiles.Add(requested with { Id = id, Name = name, Hotkey = null });
        }
        var proposed = library with { Profiles = profiles.ToImmutable() };
        // Confirm that the complete result fits the on-disk contract before presenting it.
        ConfigurationJson.Serialize(proposed);
        return new(export.Profiles, proposed, validation.Issues);
    }

    private static ValidationResult Validate(ProfileExport export) =>
        ConfigurationValidator.Validate(new(export.SchemaVersion, new Settings(), export.Profiles));
}
