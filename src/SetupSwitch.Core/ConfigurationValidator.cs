using System.Collections.Immutable;
using System.Text.RegularExpressions;

namespace SetupSwitch.Core;

public static partial class ConfigurationValidator
{
    public const int MaxBytes = 1024 * 1024;
    public const int MaxDepth = 16;
    public static readonly ImmutableHashSet<string> IconIds = ["profile", "game", "work", "media", "leaf"];

    public static ValidationResult Validate(Configuration config)
    {
        var issues = ImmutableArray.CreateBuilder<ValidationIssue>();
        void Error(string at, string message) => issues.Add(new(at, message));
        if (config.SchemaVersion != 1) Error("schemaVersion", "Unsupported schema version.");
        if (config.Settings is null) Error("settings", "Settings are required.");
        else if (config.Settings.Version != 1) Error("settings.version", "Unsupported settings version.");
        if (config.Profiles.IsDefault || config.Profiles.Length > 100)
        {
            Error("profiles", "A library must contain at most 100 profiles.");
            return new(issues.ToImmutable());
        }
        var ids = new HashSet<Guid>();
        var hotkeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in config.Profiles)
        {
            if (profile is null) { Error("profiles", "Null profile."); continue; }
            var at = $"profiles[{profile.Id}]";
            if (profile.Id == Guid.Empty || !ids.Add(profile.Id)) Error(at, "Empty or duplicate ID.");
            if (!TextValid(profile.Name, 80, true)) Error(at, "Name must contain 1–80 characters without controls.");
            if (!TextValid(profile.IconId, 32, true)) Error(at, "Invalid icon ID.");
            else if (!IconIds.Contains(profile.IconId)) issues.Add(new(at, "Unknown icon; display the default profile icon.", true));
            if (profile.AccentColor is null || !ColorPattern().IsMatch(profile.AccentColor)) Error(at, "Expected #RRGGBB accent.");
            if (profile.PowerPlanId == Guid.Empty) Error(at, "Invalid power-plan ID.");
            if (profile.Hotkey is not null)
            {
                var canonical = NormalizeHotkey(profile.Hotkey);
                if (canonical is null || !hotkeys.Add(canonical)) Error(at, "Invalid, reserved or duplicate hotkey.");
            }
            if (profile.Rules.IsDefault || profile.Rules.Length > 100) { Error(at, "At most 100 rules are allowed."); continue; }
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rule in profile.Rules)
            {
                if (rule is null) { Error(at, "Null application rule."); continue; }
                var path = NormalizeLocalPath(rule.ExecutablePath, executable: true);
                if (path is null || !paths.Add(path)) Error(at, "Invalid or duplicate executable path.");
                if (!Enum.IsDefined(rule.Action) || (rule.Priority is { } p && !Enum.IsDefined(p))) Error(at, "Unknown action or priority.");
                if (rule.TargetDisplayPath is { } display && (display.Length > 512 ||
                    !display.StartsWith(@"\\?\DISPLAY#", StringComparison.OrdinalIgnoreCase) || display.Any(char.IsControl)))
                    Error(at, "Invalid target display identity.");
                if (rule.Arguments is null || rule.Arguments.Length > 4096 || rule.Arguments.Contains('\0')) Error(at, "Invalid arguments.");
                if (rule.WorkingDirectory is not null && NormalizeLocalPath(rule.WorkingDirectory, false) is null) Error(at, "Invalid working directory.");
            }
        }
        if (config.Settings?.DefaultProfileId is { } id && !ids.Contains(id)) Error("settings.defaultProfileId", "Default profile must exist.");
        if (config.Settings is { AdditionalDisplayRules.IsDefault: true })
        { Error("settings.additionalDisplayRules", "Display rules must be an array."); return new(issues.ToImmutable()); }
        var displayRules = config.Settings?.GetDisplayRules() ?? [];
        if (displayRules.Length > 32) Error("settings.displayRules", "At most 32 display rules are allowed.");
        var displayPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var display in displayRules)
        {
            if (display is null) { Error("settings.displayRules", "Null display rule."); continue; }
            if (!displayPaths.Add(display.DevicePath)) Error("settings.displayRules", "Only one rule per display is allowed.");
            if (!TextValid(display.DevicePath, 512, true) || !display.DevicePath.StartsWith(@"\\?\DISPLAY#", StringComparison.OrdinalIgnoreCase))
                Error("settings.displayRule", "Select a Windows display identity.");
            if (display.UseFallback && !ids.Contains(display.ProfileId)) Error("settings.displayRule", "Fallback profile must exist.");
            if (display.InactiveProfileId is { } inactive && !ids.Contains(inactive)) Error("settings.displayRule", "Inactive-state target profile must exist.");
            if (!display.UseFallback && display.ProfileId != Guid.Empty) Error("settings.displayRule", "Disabled fallback must not reference a profile.");
            if (display.Mappings.IsDefault || display.Mappings.Length > 100)
                Error("settings.displayRule", "At most 100 profile mappings are allowed.");
            else
            {
                var sources = new HashSet<Guid>();
                foreach (var mapping in display.Mappings)
                {
                    if (mapping is null || !ids.Contains(mapping.SourceProfileId) || !ids.Contains(mapping.TargetProfileId))
                        Error("settings.displayRule", "Each mapping must reference existing source and target profiles.");
                    else if (!sources.Add(mapping.SourceProfileId)) Error("settings.displayRule", "Only one mapping per source profile is allowed.");
                }
                if (!display.UseFallback && display.Mappings.IsEmpty && display.InactiveProfileId is null) Error("settings.displayRule", "Add a mapping or enable the fallback.");
            }
        }
        return new(issues.ToImmutable());
    }

    private static bool TextValid(string? text, int max, bool nonblank) => text is not null &&
        text.Length <= max && (!nonblank || !string.IsNullOrWhiteSpace(text)) && !text.Any(char.IsControl);

    // Lexical normalization only: filesystem aliases remain the Windows adapter's responsibility.
    public static string? NormalizeLocalPath(string? path, bool executable)
    {
        if (!TextValid(path, 1024, true) || !DrivePattern().IsMatch(path!)) return null;
        var normalized = path!.Replace('/', '\\');
        if (normalized[2..].Any(c => "<>\"|?*:".Contains(c))) return null;
        var parts = new List<string>();
        foreach (var part in normalized[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            if (part == "..") { if (parts.Count == 0) return null; parts.RemoveAt(parts.Count - 1); continue; }
            if (part.EndsWith(' ') || part.EndsWith('.') || DevicePattern().IsMatch(part)) return null;
            parts.Add(part);
        }
        var result = char.ToUpperInvariant(normalized[0]) + ":\\" + string.Join('\\', parts);
        return executable && (parts.Count == 0 || !result.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) ? null : result;
    }

    public static string? NormalizeHotkey(string text)
    {
        if (!TextValid(text, 64, true)) return null;
        var parts = text.ToUpperInvariant().Split('+');
        if (parts.Length < 2 || parts.Distinct().Count() != parts.Length) return null;
        var modifiers = parts[..^1];
        if (modifiers.Any(m => m is not ("CTRL" or "ALT" or "SHIFT"))) return null;
        var key = parts[^1];
        if (!KeyPattern().IsMatch(key)) return null;
        if (key == "F12") return null; // Reserved for the Windows debugger.
        if (modifiers.Contains("ALT") && key == "F4") return null;
        return string.Join('+', modifiers.Order(StringComparer.Ordinal)) + "+" + key;
    }

    [GeneratedRegex("^#[0-9a-fA-F]{6}\\z")] private static partial Regex ColorPattern();
    [GeneratedRegex("^[a-zA-Z]:[\\\\/]")] private static partial Regex DrivePattern();
    [GeneratedRegex("^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])($|\\.)", RegexOptions.IgnoreCase)] private static partial Regex DevicePattern();
    [GeneratedRegex("^([A-Z0-9]|F([1-9]|1[0-9]|2[0-4]))$")] private static partial Regex KeyPattern();
}
