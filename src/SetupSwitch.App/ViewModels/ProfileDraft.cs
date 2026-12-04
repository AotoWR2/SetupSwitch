using System.Collections.ObjectModel;
using System.Collections.Immutable;
using SetupSwitch.Core;

namespace SetupSwitch.App.ViewModels;

public sealed record PowerOption(Guid? Id, string Name) { public override string ToString() => Name; }
public sealed record PriorityOption(ProcessPriority? Value, string Name) { public override string ToString() => Name; }
public sealed record IconOption(string Id, string Glyph, string Name) { public override string ToString() => Name; }
public sealed class ProfileRow(Profile profile) : ObservableObject
{
    public Profile Profile { get; } = profile;
    private ProfileDraft? draft;
    private bool isNew;
    public string Name => draft?.Name ?? Profile.Name;
    public string Accent => Profile.AccentColor;
    public string Glyph => ProfileDraft.Icons.FirstOrDefault(i => i.Id == Profile.IconId)?.Glyph ?? "\uE80F";
    public string Summary => (isNew || draft?.IsDirty == true ? "Unsaved · " : "") + $"{draft?.Rules.Count ?? Profile.Rules.Length} application rules";
    public void AttachDraft(ProfileDraft? value, bool newProfile = false)
    {
        if (draft is not null) draft.PropertyChanged -= OnDraftChanged;
        draft = value; isNew = newProfile;
        if (draft is not null) draft.PropertyChanged += OnDraftChanged;
        Notify(nameof(Name)); Notify(nameof(Summary));
    }
    private void OnDraftChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    { Notify(nameof(Name)); Notify(nameof(Summary)); }
    public override string ToString() => Name;
}

public sealed class RuleDraft : ObservableObject
{
    private string path, arguments, directory;
    private ActivationAction action;
    private ProcessPriority? priority;
    private string? targetDisplayPath;
    public RuleDraft(ApplicationRule rule)
    { path = rule.ExecutablePath; arguments = rule.Arguments; directory = rule.WorkingDirectory ?? ""; action = rule.Action; priority = rule.Priority; targetDisplayPath = rule.TargetDisplayPath; }
    public string ExecutablePath { get => path; set => Set(ref path, value); }
    public string Arguments { get => arguments; set => Set(ref arguments, value); }
    public string WorkingDirectory { get => directory; set => Set(ref directory, value); }
    public ActivationAction Action { get => action; set => Set(ref action, value); }
    public ProcessPriority? Priority { get => priority; set => Set(ref priority, value); }
    public string? TargetDisplayPath { get => targetDisplayPath; set => Set(ref targetDisplayPath, value); }
    public ApplicationRule ToRule() => new(path, action, arguments, string.IsNullOrWhiteSpace(directory) ? null : directory, priority) { TargetDisplayPath = targetDisplayPath };
}

public sealed class ProfileDraft : ObservableObject
{
    public static IReadOnlyList<IconOption> Icons { get; } =
    [
        new("profile", "\uE80F", "Profile"), new("game", "\uE7FC", "Game"),
        new("work", "\uE821", "Work"), new("media", "\uE714", "Media"), new("leaf", "\uE8BE", "Leaf")
    ];
    public static IReadOnlyList<PriorityOption> Priorities { get; } =
        new[] { new PriorityOption(null, "Leave unchanged") }.Concat(Enum.GetValues<ProcessPriority>().Select(p => new PriorityOption(p, p.ToString()))).ToArray();
    public static IReadOnlyList<ActivationAction> Actions { get; } = Enum.GetValues<ActivationAction>();
    private readonly Profile original;
    private string name, iconId, accent, hotkey;
    private bool allowsClosing, dirty;
    private Guid? powerId;
    public ProfileDraft(Profile profile)
    {
        original = profile; name = profile.Name; iconId = profile.IconId; accent = profile.AccentColor;
        hotkey = profile.Hotkey ?? "";
        allowsClosing = profile.AllowsClosing; powerId = profile.PowerPlanId;
        foreach (var rule in profile.Rules) AddRule(new(rule));
        Rules.CollectionChanged += (_, e) =>
        {
            if (e.OldItems is not null) foreach (RuleDraft rule in e.OldItems) rule.PropertyChanged -= RuleChanged;
            if (e.NewItems is not null) foreach (RuleDraft rule in e.NewItems) rule.PropertyChanged += RuleChanged;
            IsDirty = true;
        };
        IsDirty = false;
        PropertyChanged += (_, e) => { if (e.PropertyName != nameof(IsDirty)) IsDirty = true; };
    }
    public Guid Id => original.Id;
    public string Name { get => name; set => Set(ref name, value); }
    public string IconId { get => iconId; set => Set(ref iconId, value); }
    public string AccentColor { get => accent; set => Set(ref accent, value); }
    public string Hotkey { get => hotkey; set => Set(ref hotkey, value); }
    public Guid? PowerPlanId { get => powerId; set => Set(ref powerId, value); }
    public bool AllowsClosing { get => allowsClosing; set => Set(ref allowsClosing, value); }
    public bool IsDirty { get => dirty; private set => Set(ref dirty, value); }
    public ObservableCollection<RuleDraft> Rules { get; } = [];
    public void AddRule(RuleDraft rule)
    {
        Rules.Add(rule);
        rule.PropertyChanged -= RuleChanged;
        rule.PropertyChanged += RuleChanged;
    }
    private void RuleChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => IsDirty = true;
    public Profile ToProfile() => original with
    {
        Name = name, IconId = iconId, AccentColor = accent, PowerPlanId = powerId,
        Hotkey = string.IsNullOrWhiteSpace(hotkey) ? null : hotkey.Trim(),
        AllowsClosing = allowsClosing, Rules = Rules.Select(r => r.ToRule()).ToImmutableArray()
    };
}
