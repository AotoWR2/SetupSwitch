using System.Collections.ObjectModel;
using System.Collections.Immutable;
using System.IO;
using System.Windows.Threading;
using SetupSwitch.App.Services;
using SetupSwitch.Core;

namespace SetupSwitch.App.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    private readonly ConfigurationStore store;
    private readonly ProfileCoordinator coordinator;
    private readonly IApplicationDiscovery discovery;
    private readonly Func<CancellationToken, Task<PowerPlanListResult>> readPlans;
    private readonly IDesktopDialogs dialogs;
    private readonly ActivityLog log;
    private readonly IStartupRegistration? startup;
    private StartupRegistrationState? startupState;
    private bool startupEnabled, startupHandled;
    private Task<TransitionResult>? shutdownTask;
    public bool StartupEnabled { get => startupEnabled; set => Set(ref startupEnabled, value); }
    public string StartupStatus => startupState?.Detail ?? "Startup registration is unavailable.";
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private readonly CancellationTokenSource lifetime = new();
    private readonly CancellationToken lifetimeToken;
    private CancellationTokenSource? discoveryCancellation;
    private CancellationTokenSource? importCancellation;
    public bool PreparingImport => importCancellation is not null;
    private Configuration library = Configuration.Empty;
    private CoordinatorSnapshot? lastSnapshot;
    private HashSet<OperationResult> previousResults = new(ReferenceEqualityComparer.Instance);
    private ProfileRow? selected;
    private ProfileDraft? draft;
    private RuleDraft? selectedRule;
    private ApplicationCandidate? candidate;
    private string page = "Overview", message = "Loading your profiles…", status = "Inactive", activeName = "No active profile", pending = "", pickerTitle = "", search = "";
    private bool working, ready, recovery, pickerOpen, settingsVeto = true, refreshing, shuttingDown;
    private Guid? defaultProfileId;
    private IReadOnlyList<ApplicationCandidate> allCandidates = [];
    private readonly List<UiCommand> commands = [];
    private HotkeyBindings? hotkeys;
    public Task HotkeyExecution { get; private set; } = Task.CompletedTask;
    public string HotkeyStatus => hotkeys?.Status ?? "Shortcuts are unavailable until the window is ready.";
    public void ConfigureHotkeys(IHotkeyRegistration registration)
    {
        if (ready || hotkeys is not null) throw new InvalidOperationException("Configure shortcuts before loading profiles.");
        hotkeys = new(registration);
    }
    public void HandleHotkey(int nativeId)
    {
        if (!CanActivateSavedProfile || !HotkeyExecution.IsCompleted || hotkeys?.Resolve(nativeId) is not { } id) return;
        HotkeyExecution = ActivateHotkeyAsync(id);
    }
    private async Task ActivateHotkeyAsync(Guid id)
    {
        try { await ActivateSavedProfileAsync(id); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Message = $"Shortcut activation could not finish ({ex.GetType().Name}). Review Activity."; }
    }

    public MainViewModel(ConfigurationStore store, ProfileCoordinator coordinator, IApplicationDiscovery discovery,
        Func<CancellationToken, Task<PowerPlanListResult>> readPlans, IDesktopDialogs dialogs, ActivityLog log,
        IStartupRegistration? startup = null)
    {
        lifetimeToken = lifetime.Token;
        this.store = store; this.coordinator = coordinator; this.discovery = discovery;
        this.readPlans = readPlans; this.dialogs = dialogs; this.log = log;
        this.startup = startup;
        OverviewCommand = Command(() => Navigate("Overview"));
        ProfilesCommand = Command(() => Navigate("Profiles"));
        ActivityCommand = Command(() => Navigate("Activity"));
        SettingsCommand = Command(() => Navigate("Settings"));
        NewCommand = Command(NewProfile, () => CanEdit);
        SaveCommand = AsyncCommand(SaveProfileAsync, () => CanEdit && Draft is not null);
        DuplicateCommand = AsyncCommand(DuplicateAsync, () => CanEdit && selected is not null);
        DeleteCommand = AsyncCommand(DeleteAsync, () => CanEdit && selected is not null && coordinator.Snapshot.ActiveProfile?.Id != selected.Profile.Id);
        ActivateCommand = AsyncCommand(ActivateAsync, () => CanEdit && selected is not null && !coordinator.Snapshot.IsBusy);
        DeactivateCommand = AsyncCommand(DeactivateAsync, () => CanSelectProfile && !coordinator.Snapshot.IsBusy);
        BrowseCommand = AsyncCommand(BrowseAsync, () => CanEdit && Draft is not null);
        RunningCommand = AsyncCommand(() => DiscoverAsync(false), () => CanEdit && Draft is not null);
        InstalledCommand = AsyncCommand(() => DiscoverAsync(true), () => CanEdit && Draft is not null);
        AddRuleCommand = Command(() => { Draft!.AddRule(new(new("", ActivationAction.None))); SelectedRule = Draft.Rules.Last(); }, () => CanEdit && Draft is not null && Draft.Rules.Count < 100);
        RemoveRuleCommand = Command(() => { if (SelectedRule is { } rule) Draft!.Rules.Remove(rule); SelectedRule = null; }, () => CanEdit && Draft is not null && SelectedRule is not null);
        ChooseCandidateCommand = Command(() => { if (Candidate is { } app) AddCandidate(app); }, () => CanModify && PickerOpen && Candidate?.ExecutablePath is not null);
        ClosePickerCommand = Command(ClosePicker, () => PickerOpen);
        SaveSettingsCommand = AsyncCommand(SaveSettingsAsync, () => CanEdit);
        ClearDefaultCommand = Command(() => DefaultProfileId = null, () => CanEdit);
        ImportCommand = AsyncCommand(ImportAsync, () => CanEdit);
        CancelImportCommand = Command(() =>
        {
            importCancellation?.Cancel();
            Message = "Cancelling import checks…";
            RefreshCommands();
        }, () => importCancellation is { IsCancellationRequested: false });
        ExportCommand = AsyncCommand(ExportAsync, () => CanEdit && Profiles.Count > 0);
        ReloadCommand = AsyncCommand(InitializeAsync, () => !working && !pickerOpen && !shuttingDown && coordinator.Snapshot.ActiveProfile is null);
    }

    public ObservableCollection<ProfileRow> Profiles { get; } = [];
    public ObservableCollection<PowerOption> PowerPlans { get; } = [new(null, "Leave unchanged")];
    public ObservableCollection<ActivityEntry> Activity { get; } = [];
    public ObservableCollection<ApplicationCandidate> Candidates { get; } = [];
    public IReadOnlyList<IconOption> Icons => ProfileDraft.Icons;
    public IReadOnlyList<PriorityOption> Priorities => ProfileDraft.Priorities;
    public IReadOnlyList<ActivationAction> Actions => ProfileDraft.Actions;
    public string Page { get => page; private set => Set(ref page, value); }
    public string Message { get => message; private set => Set(ref message, value); }
    public string Status { get => status; private set => Set(ref status, value); }
    public string ActiveName { get => activeName; private set => Set(ref activeName, value); }
    public string Pending { get => pending; private set => Set(ref pending, value); }
    public string ProfileCount => $"{Profiles.Count} profiles";
    public bool IsEmpty => Profiles.Count == 0;
    public bool IsWorking { get => working; private set { Set(ref working, value); Notify(nameof(CanEdit)); Notify(nameof(CanChangeClosingVeto)); Notify(nameof(CanSelectProfile)); RefreshCommands(); } }
    private bool CanModify => ready && !recovery && !working && !shuttingDown;
    public bool CanEdit => CanModify && !pickerOpen;
    public bool CanActivateSavedProfile => CanEdit && !coordinator.Snapshot.IsBusy;
    public bool CanChangeClosingVeto => ready && !recovery && !shuttingDown;
    public bool CanSelectProfile => ready && !working && !shuttingDown && !pickerOpen;
    public bool RecoveryRequired { get => recovery; private set { Set(ref recovery, value); Notify(nameof(CanEdit)); } }
    public string DataPath => ConfigurationStore.DefaultPath;
    public ProfileDraft? Draft { get => draft; private set { Set(ref draft, value); Notify(nameof(HasDraft)); RefreshCommands(); } }
    public bool HasDraft => Draft is not null;
    public string ActiveEditNotice => Draft?.Id == coordinator.Snapshot.ActiveProfile?.Id
        ? "This profile is active. Saved changes apply on next activation." : "Saving a profile does not activate it.";
    public ProfileRow? SelectedProfile
    {
        get => selected;
        set
        {
            if (selected == value) return;
            if (!ConfirmDiscard()) { dispatcher.BeginInvoke(() => Notify(nameof(SelectedProfile))); return; }
            selected = value;
            Notify();
            LoadDraft(value?.Profile);
        }
    }
    public RuleDraft? SelectedRule { get => selectedRule; set { Set(ref selectedRule, value); Notify(nameof(PrioritySelection)); RefreshCommands(); } }
    public PowerOption? PowerSelection
    {
        get => PowerPlans.FirstOrDefault(p => p.Id == Draft?.PowerPlanId);
        set { if (Draft is not null && value is not null) { Draft.PowerPlanId = value.Id; Notify(); } }
    }
    public IconOption IconSelection
    {
        get => Icons.FirstOrDefault(i => i.Id == Draft?.IconId) ?? Icons[0];
        set { if (Draft is not null && value is not null) { Draft.IconId = value.Id; Notify(); } }
    }
    public PriorityOption? PrioritySelection
    {
        get => Priorities.FirstOrDefault(p => p.Value == SelectedRule?.Priority);
        set { if (SelectedRule is not null && value is not null) { SelectedRule.Priority = value.Value; Notify(); } }
    }
    public bool PickerOpen
    {
        get => pickerOpen;
        private set
        {
            if (!Set(ref pickerOpen, value)) return;
            Notify(nameof(CanEdit)); Notify(nameof(CanSelectProfile)); RefreshCommands();
        }
    }
    public string PickerTitle { get => pickerTitle; private set => Set(ref pickerTitle, value); }
    public ApplicationCandidate? Candidate { get => candidate; set { Set(ref candidate, value); RefreshCommands(); } }
    public string Search
    {
        get => search;
        set { if (Set(ref search, value)) FilterCandidates(); }
    }
    public bool SettingsVeto
    {
        get => settingsVeto;
        set
        {
            if (!Set(ref settingsVeto, value)) return;
            // Turning the safety veto on takes effect immediately, even before persistence succeeds.
            if (value) coordinator.DisableAutomaticClosing = true;
        }
    }
    public Guid? DefaultProfileId { get => defaultProfileId; set => Set(ref defaultProfileId, value); }

    public UiCommand OverviewCommand { get; }
    public UiCommand ProfilesCommand { get; }
    public UiCommand ActivityCommand { get; }
    public UiCommand SettingsCommand { get; }
    public UiCommand NewCommand { get; }
    public UiCommand SaveCommand { get; }
    public UiCommand DuplicateCommand { get; }
    public UiCommand DeleteCommand { get; }
    public UiCommand ActivateCommand { get; }
    public UiCommand DeactivateCommand { get; }
    public UiCommand BrowseCommand { get; }
    public UiCommand RunningCommand { get; }
    public UiCommand InstalledCommand { get; }
    public UiCommand AddRuleCommand { get; }
    public UiCommand RemoveRuleCommand { get; }
    public UiCommand ChooseCandidateCommand { get; }
    public UiCommand ClosePickerCommand { get; }
    public UiCommand SaveSettingsCommand { get; }
    public UiCommand ClearDefaultCommand { get; }
    public UiCommand ReloadCommand { get; }
    public UiCommand ImportCommand { get; }
    public UiCommand CancelImportCommand { get; }
    public UiCommand ExportCommand { get; }

    private async Task ImportAsync()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetimeToken);
        IsWorking = true;
        try
        {
            var path = dialogs.PickImport();
            if (path is null) return;
            var current = library;
            importCancellation = cancellation;
            Notify(nameof(PreparingImport)); RefreshCommands();
            Message = "Reading import and checking availability…";
            var progress = new Progress<string>(message =>
            {
                // Progress callbacks may already be queued when cancellation or completion occurs.
                if (ReferenceEquals(importCancellation, cancellation) && !cancellation.IsCancellationRequested)
                    Message = message;
            });
            var (preview, review) = await Task.Run(() => ProfileTransferFiles.ReadPreviewAsync(
                path, current, discovery, readPlans, cancellation.Token, progress), cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            importCancellation = null;
            Notify(nameof(PreparingImport)); RefreshCommands();
            if (preview.RequestedProfiles.IsEmpty) { Message = "The import contains no profiles."; return; }
            if (!dialogs.ReviewImport(review)) { Message = "Import cancelled. No profiles were changed."; return; }
            lifetimeToken.ThrowIfCancellationRequested();
            if (!await PersistAsync(preview.ProposedConfiguration)) return;
            // Append without replacing the editor, active snapshot, or unsaved Settings selections.
            foreach (var profile in library.Profiles.Skip(current.Profiles.Length)) Profiles.Add(new(profile));
            Notify(nameof(ProfileCount)); Notify(nameof(IsEmpty));
            Message = $"Imported {preview.RequestedProfiles.Length} profiles as copies. Shortcuts are unassigned. Review unavailable targets before activation.";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        { Message = "Import cancelled. No profiles were changed."; }
        catch (System.Text.Json.JsonException) { Message = "Import rejected: invalid, unsupported or oversized profile JSON. No profiles were changed."; }
        catch (ArgumentException) { Message = "Import rejected: the profiles or combined library exceed the configuration limits."; }
        catch (IOException) { Message = "Import could not read or save the file. Check access and try again."; }
        catch (UnauthorizedAccessException) { Message = "Import file access was denied."; }
        finally { importCancellation = null; Notify(nameof(PreparingImport)); IsWorking = false; }
    }

    private async Task ExportAsync()
    {
        IsWorking = true;
        try
        {
            if (!dialogs.Confirm("Export all saved profiles? Local paths and application arguments may reveal personal data. Unsaved edits are excluded.", "Export profiles")) return;
            var path = dialogs.PickExport();
            if (path is null) return;
            var destination = Path.GetFullPath(path);
            if (string.Equals(destination, store.FilePath, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(destination, store.FilePath + ".bak", StringComparison.OrdinalIgnoreCase))
            { Message = "Choose an export file separate from the configuration and its backup."; return; }
            var current = library;
            await Task.Run(() => ProfileTransferFiles.ExportAsync(path, current, lifetimeToken), lifetimeToken);
            Message = $"Exported {current.Profiles.Length} saved profiles.";
        }
        catch (IOException) { Message = "Export could not write the file. Check access and try again."; }
        catch (UnauthorizedAccessException) { Message = "Export file access was denied."; }
        finally { IsWorking = false; }
    }

    private UiCommand Command(Action action, Func<bool>? allowed = null) => AsyncCommand(() => { action(); return Task.CompletedTask; }, allowed);
    private UiCommand AsyncCommand(Func<Task> action, Func<bool>? allowed)
    {
        var command = new UiCommand(action, allowed, ex => Message = $"The action could not finish ({ex.GetType().Name}). Review your configuration and try again.");
        commands.Add(command);
        return command;
    }
    private void RefreshCommands() { foreach (var command in commands) command.Refresh(); }
    private void Navigate(string target) { if (PickerOpen) ClosePicker(); Page = target; }
    private void ClosePicker()
    {
        discoveryCancellation?.Cancel();
        PickerOpen = false;
        Candidate = null;
        allCandidates = [];
        Candidates.Clear();
        Message = "Application selection cancelled.";
    }
    public bool ConfirmDiscard() => Draft?.IsDirty != true || dialogs.Confirm("Discard unsaved profile changes?", "Unsaved profile");
    private void LoadDraft(Profile? profile)
    {
        Draft = profile is null ? null : new(profile);
        SelectedRule = Draft?.Rules.FirstOrDefault();
        if (profile?.PowerPlanId is { } id && !PowerPlans.Any(p => p.Id == id))
            PowerPlans.Add(new(id, $"Unavailable plan · {id}"));
        Notify(nameof(ActiveEditNotice));
        Notify(nameof(PowerSelection)); Notify(nameof(IconSelection));
    }

    public async Task InitializeAsync()
    {
        if (ready && !ConfirmDiscard()) return;
        IsWorking = true;
        try
        {
            var loaded = await store.LoadAsync(lifetimeToken);
            lifetimeToken.ThrowIfCancellationRequested();
            RecoveryRequired = loaded.Status is ConfigurationLoadStatus.BackupAvailable or ConfigurationLoadStatus.Failed;
            library = loaded.Configuration ?? Configuration.Empty;
            var plans = await readPlans(lifetimeToken);
            lifetimeToken.ThrowIfCancellationRequested();
            PowerPlans.Clear();
            PowerPlans.Add(new(null, "Leave unchanged"));
            foreach (var plan in plans.Plans) PowerPlans.Add(new(plan.Id, plan.Name));
            ready = true;
            ReplaceProfiles(null);
            SettingsVeto = library.Settings.DisableAutomaticClosing;
            coordinator.DisableAutomaticClosing = SettingsVeto;
            DefaultProfileId = library.Settings.DefaultProfileId;
            StartupEnabled = library.Settings.StartupEnabled;
            if (startup is not null) startupState = await startup.ReadAsync(lifetimeToken);
            lifetimeToken.ThrowIfCancellationRequested();
            Notify(nameof(StartupStatus));
            Message = loaded.Error is not null
                ? loaded.Error + " Configuration is read-only. Preserve the damaged file, review the .bak file, then use Reload after recovery."
                : plans.Result.Outcome != OperationOutcome.Succeeded ? plans.Result.Reason
                : "Ready. Choose a profile or create your first one.";
            var validationWarnings = ConfigurationValidator.Validate(library).Issues.Where(i => i.IsWarning).Select(i => i.Message).Distinct();
            Message += " " + string.Join(" ", validationWarnings);
            hotkeys?.Load(RecoveryRequired ? [] : library.Profiles);
            Notify(nameof(HotkeyStatus));
            if (hotkeys?.HasWarnings == true) Message += " " + HotkeyStatus;
            if (StartupEnabled && startupState?.MatchesExecutable != true) Message += " " + StartupStatus;
            await RefreshAsync();
        }
        finally { IsWorking = false; }
    }

    private void ReplaceProfiles(Guid? selectedId)
    {
        selected = null; Draft = null;
        Profiles.Clear();
        foreach (var profile in library.Profiles) Profiles.Add(new(profile));
        selected = Profiles.FirstOrDefault(p => p.Profile.Id == selectedId) ?? Profiles.FirstOrDefault();
        Notify(nameof(SelectedProfile));
        LoadDraft(selected?.Profile);
        DefaultProfileId = library.Settings.DefaultProfileId;
        Notify(nameof(ProfileCount)); Notify(nameof(IsEmpty)); RefreshCommands();
    }

    private void NewProfile()
    {
        if (!ConfirmDiscard()) return;
        selected = null; Notify(nameof(SelectedProfile));
        LoadDraft(Profile.Create("New profile"));
        Page = "Profiles";
        Message = "Give your profile a name, choose its actions, then save.";
    }

    private async Task<bool> PersistAsync(Configuration updated)
    {
        var saved = await store.SaveAsync(updated, lifetimeToken);
        if (!saved.Saved) { Message = saved.Error ?? "Configuration was not saved."; return false; }
        library = updated;
        return true;
    }

    private async Task SaveProfileAsync()
    {
        if (Draft is null) return;
        IsWorking = true;
        try
        {
            var profile = Draft.ToProfile();
            var proposed = library with
            {
                Profiles = library.Profiles.Any(p => p.Id == profile.Id)
                    ? library.Profiles.Select(p => p.Id == profile.Id ? profile : p).ToImmutableArray()
                    : library.Profiles.Add(profile)
            };
            var validation = ConfigurationValidator.Validate(proposed);
            if (!validation.IsValid) { Message = string.Join(" ", validation.Issues.Select(i => i.Message)); return; }
            var edit = ProfileLibrary.Save(library, profile, coordinator.Snapshot.ActiveProfile?.Id);
            string? shortcutError = null;
            using var shortcut = hotkeys?.Prepare(profile.Id, profile.Hotkey, out shortcutError);
            if (hotkeys is not null && shortcut is null)
            {
                // Retry is intentionally not attempted: registration refusal is authoritative.
                Message = $"{shortcutError} The saved profile and previous binding are unchanged.";
                return;
            }
            if (hotkeys is null && profile.Hotkey is not null) { Message = "Shortcut registration is unavailable. Try again after the window is ready."; return; }
            if (!await PersistAsync(edit.Configuration)) return;
            shortcut?.Commit();
            Notify(nameof(HotkeyStatus));
            ReplaceProfiles(profile.Id);
            var warnings = new List<string>(validation.Issues.Where(i => i.IsWarning).Select(i => i.Message));
            // Availability checks use the same discovery boundary and run off the UI thread.
            foreach (var rule in profile.Rules)
            {
                var availability = await discovery.SelectFileAsync(rule.ExecutablePath, lifetimeToken);
                if (availability.Result.Outcome != OperationOutcome.Succeeded) warnings.Add(availability.Result.Reason);
                if (rule.WorkingDirectory is { } directory && !await Task.Run(() => Directory.Exists(directory)))
                    warnings.Add("A working directory is unavailable; repair it before activation.");
            }
            if (profile.PowerPlanId is { } id && PowerPlans.Any(p => p.Id == id && p.Name.StartsWith("Unavailable plan")))
                warnings.Add("The selected power plan is unavailable.");
            Message = (edit.Notice ?? "Profile saved.") + (warnings.Count == 0 ? "" : " " + string.Join(" ", warnings.Distinct()));
        }
        finally { IsWorking = false; Notify(nameof(HotkeyStatus)); }
    }

    private async Task DuplicateAsync()
    {
        if (selected is null || !ConfirmDiscard()) return;
        IsWorking = true;
        try
        {
            var name = selected.Name.Length > 73 ? selected.Name[..73] : selected.Name;
            var edit = ProfileLibrary.Duplicate(library, selected.Profile.Id, name + " (copy)");
            if (await PersistAsync(edit.Configuration))
            { ReplaceProfiles(edit.Configuration.Profiles.Last().Id); Message = "Profile duplicated. Its shortcut is unassigned."; }
        }
        finally { IsWorking = false; }
    }

    private async Task DeleteAsync()
    {
        if (selected is null) return;
        if (!dialogs.Confirm($"Delete “{selected.Name}”? This cannot be undone.", "Delete profile")) return;
        IsWorking = true;
        try
        {
            var edit = ProfileLibrary.Delete(library, selected.Profile.Id, coordinator.Snapshot.ActiveProfile?.Id);
            if (await PersistAsync(edit.Configuration))
            {
                hotkeys?.Remove(selected.Profile.Id);
                Notify(nameof(HotkeyStatus));
                ReplaceProfiles(null); DefaultProfileId = library.Settings.DefaultProfileId; Message = edit.Notice ?? "Profile deleted.";
            }
        }
        finally { IsWorking = false; }
    }

    private async Task ActivateAsync()
    {
        if (selected is null) return;
        if (Draft?.IsDirty == true) { Message = "Save your edits before activating this profile."; Page = "Profiles"; return; }
        await ActivateSavedProfileAsync(selected.Profile.Id);
    }

    public async Task ActivateSavedProfileAsync(Guid id)
    {
        if (!CanActivateSavedProfile) { Message = "Activation is unavailable while another operation or application picker is open."; return; }
        var profile = library.Profiles.FirstOrDefault(p => p.Id == id);
        if (profile is null) { Message = "This profile no longer exists. Reopen the profile menu."; return; }
        IsWorking = true;
        try
        {
            var result = await coordinator.ActivateAsync(profile, lifetimeToken);
            Message = result.Outcome == TransitionOutcome.Completed ? "Activation finished. Review the status and operation details." : $"Activation: {result.Outcome}. Review Activity for details.";
            await RefreshAsync();
        }
        finally { IsWorking = false; }
    }
    private async Task DeactivateAsync()
    {
        IsWorking = true;
        try
        {
            var result = await coordinator.DeactivateAsync(lifetimeToken);
            Message = result.Snapshot.Status == CoordinatorStatus.InactiveRestorationPending
                ? "Restoration is incomplete. Review Activity and use Deactivate to retry."
                : $"Deactivation: {result.Outcome}. Applications are left as they are.";
            await RefreshAsync();
        }
        finally { IsWorking = false; }
    }

    private async Task DiscoverAsync(bool installed)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetimeToken);
        discoveryCancellation = cancellation;
        IsWorking = true;
        PickerOpen = true;
        PickerTitle = installed ? "Installed desktop applications" : "Running applications";
        allCandidates = [];
        Search = "";
        Candidates.Clear(); Candidate = null;
        Message = "Finding applications… You can also choose an executable file.";
        try
        {
            var found = installed ? await discovery.InstalledAsync(cancellation.Token) : await discovery.RunningAsync(cancellation.Token);
            // Some platform enumeration cannot stop immediately. Never publish its late result after Cancel/navigation.
            cancellation.Token.ThrowIfCancellationRequested();
            allCandidates = found.Applications;
            Search = ""; FilterCandidates();
            Message = $"Found {found.Applications.Length} entries." + (found.Issues.Length > 0 ? " Some entries could not be read. Use Browse if an application is missing." : "");
        }
        finally { discoveryCancellation = null; IsWorking = false; }
    }
    private void FilterCandidates()
    {
        Candidates.Clear();
        foreach (var item in allCandidates.Where(a => a.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || (a.ExecutablePath?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)))
            Candidates.Add(item);
    }
    private async Task BrowseAsync()
    {
        var file = dialogs.PickExecutable();
        if (file is null) return;
        IsWorking = true;
        try { AddCandidate(await discovery.SelectFileAsync(file, lifetimeToken)); }
        finally { IsWorking = false; }
    }
    private void AddCandidate(ApplicationCandidate app)
    {
        if (Draft is null || app.ExecutablePath is null) { Message = app.Result.Reason; return; }
        if (Draft.Rules.Count >= 100) { Message = "A profile can contain at most 100 application rules."; return; }
        var path = ConfigurationValidator.NormalizeLocalPath(app.ExecutablePath, true);
        if (Draft.Rules.Any(r => string.Equals(ConfigurationValidator.NormalizeLocalPath(r.ExecutablePath, true), path, StringComparison.OrdinalIgnoreCase)))
        { Message = "This executable already has a rule in the profile."; return; }
        var rule = new RuleDraft(new(app.ExecutablePath, ActivationAction.None, app.Arguments, app.WorkingDirectory));
        Draft.AddRule(rule); SelectedRule = rule; PickerOpen = false;
        Message = app.Result.Outcome == OperationOutcome.Succeeded ? "Application added. Choose its activation action and priority." : app.Result.Reason;
    }
    private async Task SaveSettingsAsync()
    {
        IsWorking = true;
        try
        {
            if (StartupEnabled && DefaultProfileId is null) { Message = "Choose an existing default profile before enabling startup."; return; }
            if (StartupEnabled && startup is null) { Message = "Startup registration is unavailable."; return; }
            if (StartupEnabled && startup is not null)
            {
                startupState = await startup.ReadAsync(lifetimeToken);
                Notify(nameof(StartupStatus));
                if (!startupState.CanEnable) { Message = StartupStatus; return; }
            }
            var updated = library with { Settings = library.Settings with { DefaultProfileId = DefaultProfileId, DisableAutomaticClosing = SettingsVeto, StartupEnabled = StartupEnabled } };
            if (!ConfigurationValidator.Validate(updated).IsValid) { Message = "Choose an existing default profile."; return; }
            if (!await PersistAsync(updated)) return;
            coordinator.DisableAutomaticClosing = SettingsVeto;
            Message = "Settings saved. Changing closing permission does not replay close actions.";
            if (startup is not null)
            {
                // Persist preference first: a failed disable cannot permit automatic activation on a later login.
                var result = await startup.SetEnabledAsync(StartupEnabled, lifetimeToken);
                startupState = await startup.ReadAsync(lifetimeToken);
                Notify(nameof(StartupStatus));
                Message += result.Outcome is OperationOutcome.Warning or OperationOutcome.Failed
                    ? " Startup registration is incomplete. " + result.Reason : " " + result.Reason;
            }
        }
        finally { IsWorking = false; }
    }

    public async Task<bool> ApplyStartupAsync(bool startupLaunch)
    {
        if (startupHandled) return false;
        startupHandled = true;
        if (!startupLaunch) return false;
        if (!ready || RecoveryRequired || shuttingDown) { Message = "Startup activation skipped: configuration is unavailable or requires recovery."; return false; }
        if (!library.Settings.StartupEnabled) { Message = "Startup activation skipped: startup is disabled in Settings."; return false; }
        if (library.Settings.DefaultProfileId is not { } id || !library.Profiles.Any(p => p.Id == id))
        { Message = "Startup activation skipped: choose an existing default profile in Settings."; return false; }
        if (IsWorking || coordinator.Snapshot.ActiveProfile is not null)
        { Message = "Startup activation skipped because another action has already started."; return false; }
        IsWorking = true;
        try
        {
            if (startup is null || !(startupState = await startup.ReadAsync(lifetimeToken)).MatchesExecutable)
            { Notify(nameof(StartupStatus)); Message = "Startup activation skipped. " + StartupStatus; return false; }
        }
        finally { IsWorking = false; }
        await ActivateSavedProfileAsync(id);
        return coordinator.Snapshot.ActiveProfile?.Id == id && coordinator.Snapshot.Status == CoordinatorStatus.Active;
    }

    public async Task RefreshAsync()
    {
        if (refreshing) return;
        refreshing = true;
        try
        {
            var current = coordinator.Snapshot;
            if (ReferenceEquals(current, lastSnapshot)) return;
            Status = current.Status switch
            {
                CoordinatorStatus.ActiveWithWarnings => "Active with warnings",
                CoordinatorStatus.InactiveRestorationPending => "Inactive · restoration pending",
                _ => current.Status.ToString()
            };
            ActiveName = current.ActiveProfile?.Name ?? "No active profile";
            Pending = current.CleanupIncomplete ? "Exit cleanup is incomplete." :
                current.PendingPriorityRestorations > 0 || current.PowerRestorationPending
                ? $"{current.PendingPriorityRestorations} priority restorations pending" + (current.PowerRestorationPending ? " · Power restoration pending" : "")
                : "No pending restoration failures";
            Notify(nameof(ActiveEditNotice)); RefreshCommands();
            var batch = new List<ActivityEntry>();
            foreach (var result in current.Results.Where(r => !previousResults.Contains(r)))
            {
                var entry = new ActivityEntry(DateTimeOffset.Now, current.ActiveProfile?.Name ?? "Session", result.Action, result.Target, result.Outcome.ToString(), result.Reason);
                Activity.Insert(0, entry);
                if (Activity.Count > 1000) Activity.RemoveAt(Activity.Count - 1);
                batch.Add(entry);
            }
            previousResults = new(current.Results, ReferenceEqualityComparer.Instance);
            lastSnapshot = current;
            var error = await log.AppendAsync(batch);
            if (error is not null) Message = error;
        }
        finally { refreshing = false; }
    }

    // Called on the UI thread; repeated explicit/session-ending requests share cleanup.
    public Task<TransitionResult> ShutdownAsync()
    {
        if (shutdownTask is not null) return shutdownTask;
        shuttingDown = true; RefreshCommands();
        hotkeys?.Dispose();
        Notify(nameof(HotkeyStatus));
        lifetime.Cancel();
        return shutdownTask = FinishShutdownAsync();
    }
    private async Task<TransitionResult> FinishShutdownAsync()
    {
        try
        {
            // Session shutdown may stop the dispatcher before cleanup finishes. Neither the
            // coordinator's initial yield nor logging may depend on that dispatcher surviving.
            var result = await Task.Run(coordinator.ExitAsync).ConfigureAwait(false);
            var entries = result.Results.Select(r => new ActivityEntry(DateTimeOffset.Now, "Exit", r.Action, r.Target, r.Outcome.ToString(), r.Reason)).ToArray();
            try { await log.AppendAsync(entries).WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); }
            catch (TimeoutException) { }
            return result;
        }
        finally { lifetime.Dispose(); }
    }
}
