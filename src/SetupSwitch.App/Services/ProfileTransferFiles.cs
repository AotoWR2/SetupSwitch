using System.IO;
using System.Text;
using SetupSwitch.Core;

namespace SetupSwitch.App.Services;

internal static class ProfileTransferFiles
{
    // Called on a worker: file existence checks and JSON processing must not block WPF.
    public static async Task<(ProfileImportPreview Preview, string Review)> ReadPreviewAsync(
        string path, Configuration library, IApplicationDiscovery discovery,
        Func<CancellationToken, Task<PowerPlanListResult>> readPlans, CancellationToken token,
        IProgress<string>? progress = null)
    {
        ProfileExport imported;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            4096, FileOptions.Asynchronous | FileOptions.SequentialScan))
            imported = await ProfileTransfer.ReadAsync(stream, token);
        var preview = ProfileTransfer.PrepareImport(library, imported);
        token.ThrowIfCancellationRequested();
        var plans = await readPlans(token);
        var text = new StringBuilder("Review all profiles below before choosing Import copies.\n" +
            "Applications will not be run or closed. Startup, default profile and closing veto stay unchanged.\n" +
            "All imported shortcuts will be unassigned. Unavailable targets may be saved for repair.\n\n");
        foreach (var warning in preview.Warnings) text.AppendLine(warning.Message);
        for (var i = 0; i < preview.RequestedProfiles.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            progress?.Report($"Checking imported profile {i + 1} of {preview.RequestedProfiles.Length}…");
            var profile = preview.RequestedProfiles[i];
            var copy = preview.ProposedConfiguration.Profiles[library.Profiles.Length + i];
            text.AppendLine($"\nPROFILE: {profile.Name}\nSaved name: {copy.Name}");
            text.AppendLine($"Allows automatic closing: {(profile.AllowsClosing ? "YES" : "No")}");
            text.AppendLine($"Requested shortcut: {profile.Hotkey ?? "None"} → Unassigned");
            text.AppendLine($"Icon: {profile.IconId} · Accent: {profile.AccentColor}");
            text.AppendLine($"Power plan: {profile.PowerPlanId?.ToString() ?? "Leave unchanged"}");
            if (profile.PowerPlanId is { } id && (plans.Result.Outcome != OperationOutcome.Succeeded || !plans.Plans.Any(p => p.Id == id)))
                text.AppendLine("WARNING: Power plan unavailable or could not be verified on this PC.");
            foreach (var rule in profile.Rules)
            {
                token.ThrowIfCancellationRequested();
                text.AppendLine($"\n  Executable: {rule.ExecutablePath}\n  Action: {rule.Action}\n  Priority: {rule.Priority?.ToString() ?? "Unchanged"}");
                text.AppendLine($"  Launch screen: {rule.TargetDisplayPath ?? "Unchanged"}");
                if (rule.TargetDisplayPath is not null) text.AppendLine("  Screen identity is machine-specific; verify the selection locally. Import does not move windows.");
                text.AppendLine($"  Arguments: {rule.Arguments}\n  Working directory: {rule.WorkingDirectory ?? "Default"}");
                var availability = await discovery.SelectFileAsync(rule.ExecutablePath, token);
                token.ThrowIfCancellationRequested();
                if (availability.Result.Outcome != OperationOutcome.Succeeded)
                    text.AppendLine("  WARNING: " + availability.Result.Reason);
                if (rule.WorkingDirectory is { } directory && !Directory.Exists(directory))
                    text.AppendLine("  WARNING: Working directory is unavailable.");
            }
        }
        token.ThrowIfCancellationRequested();
        return (preview, text.ToString());
    }

    public static async Task ExportAsync(string path, Configuration library, CancellationToken token)
    {
        var bytes = ProfileTransfer.Export(library.Profiles);
        var destination = Path.GetFullPath(path);
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temporary, bytes, token);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
