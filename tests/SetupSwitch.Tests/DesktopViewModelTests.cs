using SetupSwitch.App.Services;
using SetupSwitch.App.ViewModels;
using SetupSwitch.Core;

namespace SetupSwitch.Tests;

[Trait("Category", "Unit")]
public sealed class DesktopViewModelTests
{
    [Fact]
    public async Task CancellingImportChecksRejectsLateAvailabilityAndAllowsRetry()
    {
        await using var fixture = new Fixture();
        await fixture.Store.SaveAsync(Configuration.Empty);
        await fixture.Model.InitializeAsync();
        var profile = Profile.Create("Import") with { Rules = [new(@"C:\Tools\editor.exe", ActivationAction.Launch)] };
        fixture.Dialogs.File = System.IO.Path.Combine(fixture.Root, "import.json");
        await File.WriteAllBytesAsync(fixture.Dialogs.File, ProfileTransfer.Export([profile]));
        fixture.Catalog.PendingFile = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var import = fixture.Model.ImportCommand.ExecuteAsync();
        await fixture.Catalog.FileEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(fixture.Model.PreparingImport);
        Assert.False(fixture.Model.CanActivateSavedProfile);
        // The source file is no longer locked while availability checks are in progress.
        using (var file = File.Open(fixture.Dialogs.File, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        await fixture.Model.CancelImportCommand.ExecuteAsync();
        Assert.False(fixture.Model.CancelImportCommand.CanExecute(null));
        fixture.Catalog.PendingFile.SetResult(new("Late result", @"C:\Tools\editor.exe", "", null,
            new(OperationOutcome.Succeeded, "Discover", "Fixture", "Found")));
        await import;
        Assert.Null(fixture.Dialogs.Review);
        Assert.Empty(fixture.Model.Profiles);
        Assert.Empty((await fixture.Store.LoadAsync()).Configuration!.Profiles);
        Assert.Empty(fixture.Rig.Calls);
        Assert.False(fixture.Model.PreparingImport);
        Assert.False(fixture.Model.IsWorking);
        Assert.Contains("cancelled", fixture.Model.Message);
        fixture.Catalog.PendingFile = null;
        await fixture.Model.ImportCommand.ExecuteAsync();
        Assert.Single(fixture.Model.Profiles);
        Assert.NotNull(fixture.Dialogs.Review);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task ImportRequiresConfirmationAndAtomicSaveWithoutPlatformEffects(bool confirm, bool failSave)
    {
        await using var fixture = new Fixture();
        var existing = Profile.Create("Local") with { Hotkey = "Ctrl+Alt+L" };
        var original = Configuration.Empty with { Profiles = [existing], Settings = new(1, true, existing.Id, true) };
        await fixture.Store.SaveAsync(original);
        await fixture.Model.InitializeAsync();
        await fixture.Model.ActivateSavedProfileAsync(existing.Id);
        var active = fixture.Rig.Coordinator.Snapshot.ActiveProfile;
        fixture.Rig.Calls.Clear();
        fixture.Model.Draft!.Name = "Unsaved editor";
        var draft = fixture.Model.Draft;
        var imported = Profile.Create("Local") with
        {
            Hotkey = "Ctrl+Alt+I", AllowsClosing = true, PowerPlanId = Guid.NewGuid(),
            Rules = [new(@"C:\Missing\app.exe", ActivationAction.Close, "--private argument",
                System.IO.Path.Combine(fixture.Root, "missing"), ProcessPriority.AboveNormal)]
        };
        fixture.Dialogs.File = System.IO.Path.Combine(fixture.Root, "import.json");
        await File.WriteAllBytesAsync(fixture.Dialogs.File, ProfileTransfer.Export([imported]));
        fixture.Dialogs.ConfirmResult = confirm;
        fixture.Commit.Fail = failSave;
        await fixture.Model.ImportCommand.ExecuteAsync();
        var saved = (await fixture.Store.LoadAsync()).Configuration!;
        Assert.Equal(confirm && !failSave ? 2 : 1, saved.Profiles.Length);
        Assert.Equal(original.Settings, saved.Settings);
        Assert.Equal(existing.Id, saved.Profiles[0].Id);
        Assert.Same(draft, fixture.Model.Draft);
        Assert.Equal("Unsaved editor", draft.Name);
        Assert.Contains("Allows automatic closing: YES", fixture.Dialogs.Review);
        Assert.Contains("--private argument", fixture.Dialogs.Review);
        Assert.Contains("AboveNormal", fixture.Dialogs.Review);
        Assert.Contains("Power plan unavailable", fixture.Dialogs.Review);
        Assert.Contains("Working directory is unavailable", fixture.Dialogs.Review);
        Assert.Contains("Local (imported)", fixture.Dialogs.Review);
        Assert.Empty(fixture.Rig.Calls);
        Assert.Equal(0, fixture.Startup.Writes);
        Assert.Single(fixture.Hotkeys.Registered);
        Assert.Same(active, fixture.Rig.Coordinator.Snapshot.ActiveProfile);
        if (confirm && !failSave) Assert.Null(saved.Profiles[1].Hotkey);
    }

    [Fact]
    public async Task InvalidImportNeverReachesReviewOrChangesSavedProfiles()
    {
        await using var fixture = new Fixture();
        await fixture.Store.SaveAsync(Configuration.Empty);
        await fixture.Model.InitializeAsync();
        fixture.Dialogs.File = System.IO.Path.Combine(fixture.Root, "invalid.json");
        await File.WriteAllTextAsync(fixture.Dialogs.File, "{\"schemaVersion\":99,\"profiles\":[]}");
        await fixture.Model.ImportCommand.ExecuteAsync();
        Assert.Null(fixture.Dialogs.Review);
        Assert.Empty(fixture.Model.Profiles);
        Assert.Empty((await fixture.Store.LoadAsync()).Configuration!.Profiles);
        Assert.Empty(fixture.Rig.Calls);
        Assert.Contains("rejected", fixture.Model.Message);
    }

    [Fact]
    public async Task ExportUsesSavedProfilesAndCannotOverwriteConfiguration()
    {
        await using var fixture = new Fixture();
        await fixture.Store.SaveAsync(Configuration.Empty with { Profiles = [Profile.Create("Saved")] });
        await fixture.Model.InitializeAsync();
        fixture.Model.Draft!.Name = "Unsaved";
        fixture.Dialogs.File = fixture.Path;
        await fixture.Model.ExportCommand.ExecuteAsync();
        Assert.Contains("separate", fixture.Model.Message);
        Assert.Equal("Saved", (await fixture.Store.LoadAsync()).Configuration!.Profiles[0].Name);
        fixture.Dialogs.File = System.IO.Path.Combine(fixture.Root, "export.json");
        await fixture.Model.ExportCommand.ExecuteAsync();
        var exported = ProfileTransfer.Parse(await File.ReadAllBytesAsync(fixture.Dialogs.File));
        Assert.Equal("Saved", exported.Profiles[0].Name);
        Assert.Empty(fixture.Rig.Calls);
        Assert.Empty(Directory.GetFiles(fixture.Root, "*.tmp"));
    }

    [Fact]
    public async Task RepeatedShutdownSharesCleanupAndReleasesShortcutsBeforeDrainingTransition()
    {
        await using var fixture = new Fixture();
        var profile = Profile.Create("Exit fixture") with { Hotkey = "Ctrl+Alt+E", PowerPlanId = Guid.NewGuid() };
        await fixture.Store.SaveAsync(Configuration.Empty with { Profiles = [profile] });
        await fixture.Model.InitializeAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Rig.Power.BeforeWrite = async (_, _) => { entered.TrySetResult(); await release.Task; };
        var activation = fixture.Model.ActivateCommand.ExecuteAsync();
        await entered.Task;
        fixture.Model.Draft!.Name = "Unsaved draft";
        var shutdown = fixture.Model.ShutdownAsync();
        try
        {
            Assert.Same(shutdown, fixture.Model.ShutdownAsync());
            Assert.Empty(fixture.Hotkeys.Registered);
            Assert.False(fixture.Model.CanActivateSavedProfile);
            Assert.False(shutdown.IsCompleted);
        }
        finally { release.TrySetResult(); }
        await activation;
        var result = await shutdown;
        Assert.Equal(CoordinatorStatus.Exited, result.Snapshot.Status);
        Assert.Equal("Exit fixture", (await fixture.Store.LoadAsync()).Configuration!.Profiles[0].Name);
        Assert.Same(shutdown, fixture.Model.ShutdownAsync());
    }

    [Fact]
    public async Task ShutdownContinuationDoesNotRequireTheUiSynchronizationContext()
    {
        await using var fixture = new Fixture();
        await fixture.Model.InitializeAsync();
        await fixture.Model.NewCommand.ExecuteAsync();
        await fixture.Model.SaveCommand.ExecuteAsync();
        await fixture.Model.ActivateCommand.ExecuteAsync();
        var previous = SynchronizationContext.Current;
        var context = new TrackingContext();
        Task<TransitionResult> shutdown;
        try
        {
            SynchronizationContext.SetSynchronizationContext(context);
            shutdown = fixture.Model.ShutdownAsync();
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
        Assert.Equal(CoordinatorStatus.Exited, (await shutdown).Snapshot.Status);
        Assert.Equal(0, context.Posts);
    }

    private sealed class TrackingContext : SynchronizationContext
    {
        public int Posts;
        public override void Post(SendOrPostCallback callback, object? state)
        {
            Interlocked.Increment(ref Posts);
            ThreadPool.QueueUserWorkItem(_ => callback(state));
        }
    }

    [Theory]
    [InlineData(false, true, true, true, false)]
    [InlineData(true, false, true, true, false)]
    [InlineData(true, true, false, true, false)]
    [InlineData(true, true, true, false, false)]
    [InlineData(true, true, true, true, true)]
    public async Task StartupActivatesOnlyEnabledMatchingDefaultOnce(bool startupLaunch, bool enabled, bool hasDefault, bool matches, bool activates)
    {
        await using var fixture = new Fixture();
        var profile = Profile.Create("Default");
        await fixture.Store.SaveAsync(Configuration.Empty with { Profiles = [profile], Settings = new(StartupEnabled: enabled, DefaultProfileId: hasDefault ? profile.Id : null) });
        fixture.Startup.State = new(true, true, matches, "Fixture startup state");
        await fixture.Model.InitializeAsync();
        Assert.Empty(fixture.Rig.Calls);
        Assert.Equal(activates, await fixture.Model.ApplyStartupAsync(startupLaunch));
        var calls = fixture.Rig.Calls.ToArray();
        Assert.False(await fixture.Model.ApplyStartupAsync(true));
        Assert.Equal(calls, fixture.Rig.Calls);
        Assert.Equal(activates, fixture.Rig.Coordinator.Snapshot.ActiveProfile is not null);
        Assert.Equal(0, fixture.Startup.Writes);
    }

    [Fact]
    public async Task StartupSaveRequiresDefaultAndSuccessfulPersistenceBeforeRegistryChange()
    {
        await using var fixture = new Fixture();
        await fixture.Model.InitializeAsync();
        fixture.Model.StartupEnabled = true;
        await fixture.Model.SaveSettingsCommand.ExecuteAsync();
        Assert.Contains("default", fixture.Model.Message);
        Assert.Equal(0, fixture.Startup.Writes);
        await fixture.Model.NewCommand.ExecuteAsync();
        await fixture.Model.SaveCommand.ExecuteAsync();
        fixture.Model.DefaultProfileId = fixture.Model.Profiles[0].Profile.Id;
        fixture.Commit.Fail = true;
        await fixture.Model.SaveSettingsCommand.ExecuteAsync();
        Assert.Equal(0, fixture.Startup.Writes);
        fixture.Commit.Fail = false;
        fixture.Startup.FailWrite = true;
        await fixture.Model.SaveSettingsCommand.ExecuteAsync();
        Assert.Contains("incomplete", fixture.Model.Message);
        Assert.True((await fixture.Store.LoadAsync()).Configuration!.Settings.StartupEnabled);
        fixture.Startup.State = new(true, true, true, "Stale enabled entry");
        fixture.Model.StartupEnabled = false;
        await fixture.Model.SaveSettingsCommand.ExecuteAsync();
        Assert.False((await fixture.Store.LoadAsync()).Configuration!.Settings.StartupEnabled);
        Assert.False(await fixture.Model.ApplyStartupAsync(true));
        Assert.Empty(fixture.Rig.Calls);
    }
    [Fact]
    public async Task ShortcutSaveConflictAndDiskFailurePreserveSavedDefinitionAndOldRegistration()
    {
        await using var fixture = new Fixture();
        var profile = Profile.Create("Work") with { Hotkey = "Ctrl+Alt+A" };
        await fixture.Store.SaveAsync(Configuration.Empty with { Profiles = [profile] });
        await fixture.Model.InitializeAsync();
        var oldRegistration = Assert.Single(fixture.Hotkeys.Registered);
        fixture.Hotkeys.Conflicts.Add("ALT+CTRL+B");
        fixture.Model.Draft!.Hotkey = "Ctrl+Alt+B";
        await fixture.Model.SaveCommand.ExecuteAsync();
        Assert.Contains("conflict", fixture.Model.Message);
        Assert.Equal(oldRegistration, Assert.Single(fixture.Hotkeys.Registered));
        Assert.Equal("Ctrl+Alt+A", fixture.Model.Profiles[0].Profile.Hotkey);
        fixture.Model.Draft.Hotkey = "Ctrl+Alt+C";
        fixture.Commit.Fail = true;
        await fixture.Model.SaveCommand.ExecuteAsync();
        Assert.Equal(oldRegistration, Assert.Single(fixture.Hotkeys.Registered));
        Assert.Equal("Ctrl+Alt+A", (await fixture.Store.LoadAsync()).Configuration!.Profiles[0].Hotkey);
        fixture.Commit.Fail = false;
        await fixture.Model.SaveCommand.ExecuteAsync();
        Assert.Equal("ALT+CTRL+C", Assert.Single(fixture.Hotkeys.Registered).Value);
        Assert.Equal("Ctrl+Alt+C", fixture.Model.Profiles[0].Profile.Hotkey);
        await fixture.Model.DeleteCommand.ExecuteAsync();
        Assert.Empty(fixture.Hotkeys.Registered);
    }

    [Fact]
    public async Task RepeatedShortcutMessagesDuringTransitionAreDroppedRatherThanQueued()
    {
        await using var fixture = new Fixture();
        var profile = Profile.Create("Work") with { Hotkey = "Ctrl+Alt+A", PowerPlanId = Guid.NewGuid() };
        await fixture.Store.SaveAsync(Configuration.Empty with { Profiles = [profile] });
        await fixture.Model.InitializeAsync();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Rig.Power.BeforeWrite = (_, _) => release.Task;
        var nativeId = Assert.Single(fixture.Hotkeys.Registered).Key;
        fixture.Model.HandleHotkey(nativeId);
        var execution = fixture.Model.HotkeyExecution;
        try
        {
            Assert.True(fixture.Model.IsWorking);
            for (var i = 0; i < 10; i++) fixture.Model.HandleHotkey(nativeId);
            Assert.Same(execution, fixture.Model.HotkeyExecution);
        }
        finally { release.TrySetResult(); }
        await execution;
        Assert.Single(fixture.Rig.Power.Writes);
        Assert.Equal(profile.Id, fixture.Rig.Coordinator.Snapshot.ActiveProfile!.Id);
    }
    [Fact]
    public async Task TrayActivationUsesSavedProfileWithoutDiscardingTheEditorDraft()
    {
        await using var fixture = new Fixture();
        var first = Profile.Create("First");
        var second = Profile.Create("Second");
        await fixture.Store.SaveAsync(Configuration.Empty with { Profiles = [first, second] });
        await fixture.Model.InitializeAsync();
        fixture.Model.Draft!.Name = "Unsaved editor name";
        await fixture.Model.ActivateSavedProfileAsync(second.Id);
        Assert.Equal(second, fixture.Rig.Coordinator.Snapshot.ActiveProfile);
        Assert.Equal(first.Id, fixture.Model.SelectedProfile!.Profile.Id);
        Assert.Equal("Unsaved editor name", fixture.Model.Draft.Name);
        Assert.True(fixture.Model.Draft.IsDirty);
        var calls = fixture.Rig.Calls.ToArray();
        await fixture.Model.ActivateSavedProfileAsync(Guid.NewGuid());
        Assert.Equal(calls, fixture.Rig.Calls);
        Assert.Equal(second, fixture.Rig.Coordinator.Snapshot.ActiveProfile);
        await fixture.Model.RunningCommand.ExecuteAsync();
        await fixture.Model.ActivateSavedProfileAsync(first.Id);
        Assert.Equal(second, fixture.Rig.Coordinator.Snapshot.ActiveProfile);
    }

    [Fact]
    public void EditorOffersOnlyUnchangedAndFourSupportedPriorities()
    {
        Assert.Equal(new ProcessPriority?[] { null, ProcessPriority.Idle, ProcessPriority.BelowNormal,
            ProcessPriority.Normal, ProcessPriority.AboveNormal }, ProfileDraft.Priorities.Select(p => p.Value));
    }

    [Fact]
    public async Task EditorValidationAndFailedWritesPreserveSavedLibraryAndDraft()
    {
        await using var fixture = new Fixture();
        await fixture.Model.InitializeAsync();
        await fixture.Model.NewCommand.ExecuteAsync();
        fixture.Model.Draft!.Name = "";
        await fixture.Model.SaveCommand.ExecuteAsync();
        Assert.Empty(fixture.Model.Profiles);
        Assert.Contains("Name", fixture.Model.Message);
        fixture.Model.Draft.Name = "Focus";
        await fixture.Model.SaveCommand.ExecuteAsync();
        Assert.Single(fixture.Model.Profiles);
        fixture.Commit.Fail = true;
        fixture.Model.Draft!.Name = "Unsaved";
        await fixture.Model.SaveCommand.ExecuteAsync();
        Assert.Equal("Focus", fixture.Model.Profiles[0].Name);
        Assert.Equal("Unsaved", fixture.Model.Draft.Name);
        Assert.True(fixture.Model.Draft.IsDirty);
        Assert.Equal("Focus", (await fixture.Store.LoadAsync()).Configuration!.Profiles[0].Name);
    }

    [Fact]
    public async Task ActiveEditWaitsForReactivationAndActiveDeleteIsDisabled()
    {
        await using var fixture = new Fixture();
        await fixture.Model.InitializeAsync();
        await fixture.Model.NewCommand.ExecuteAsync();
        fixture.Model.Draft!.Name = "Original";
        await fixture.Model.SaveCommand.ExecuteAsync();
        await fixture.Model.ActivateCommand.ExecuteAsync();
        Assert.False(fixture.Model.DeleteCommand.CanExecute(null));
        fixture.Model.Draft!.Name = "Edited";
        await fixture.Model.SaveCommand.ExecuteAsync();
        Assert.Equal("Original", fixture.Rig.Coordinator.Snapshot.ActiveProfile!.Name);
        Assert.Contains("next activation", fixture.Model.Message);
        await fixture.Model.ActivateCommand.ExecuteAsync();
        Assert.Equal("Edited", fixture.Rig.Coordinator.Snapshot.ActiveProfile!.Name);
        await fixture.Model.DeactivateCommand.ExecuteAsync();
        Assert.True(fixture.Model.DeleteCommand.CanExecute(null));
    }

    [Fact]
    public async Task DuplicateClearsShortcutAndDeletingDefaultWarns()
    {
        await using var fixture = new Fixture();
        var original = Profile.Create("Work") with { Hotkey = "Ctrl+Alt+W" };
        await fixture.Store.SaveAsync(Configuration.Empty with { Profiles = [original], Settings = new(DefaultProfileId: original.Id) });
        await fixture.Model.InitializeAsync();
        await fixture.Model.DuplicateCommand.ExecuteAsync();
        Assert.Equal(2, fixture.Model.Profiles.Count);
        Assert.Null(fixture.Model.SelectedProfile!.Profile.Hotkey);
        fixture.Model.SelectedProfile = fixture.Model.Profiles[0];
        await fixture.Model.DeleteCommand.ExecuteAsync();
        Assert.Null(fixture.Model.DefaultProfileId);
        Assert.Contains("startup", fixture.Model.Message);
    }

    [Fact]
    public async Task DiscoveryPathsNeverExecuteAndDuplicateTargetsAreRejected()
    {
        await using var fixture = new Fixture();
        await fixture.Model.InitializeAsync();
        await fixture.Model.NewCommand.ExecuteAsync();
        await fixture.Model.RunningCommand.ExecuteAsync();
        fixture.Model.Candidate = fixture.Model.Candidates[0];
        await fixture.Model.ChooseCandidateCommand.ExecuteAsync();
        await fixture.Model.InstalledCommand.ExecuteAsync();
        fixture.Model.Candidate = fixture.Model.Candidates[0];
        await fixture.Model.ChooseCandidateCommand.ExecuteAsync();
        Assert.Single(fixture.Model.Draft!.Rules);
        Assert.Contains("already", fixture.Model.Message);
        await fixture.Model.ClosePickerCommand.ExecuteAsync();
        fixture.Dialogs.File = @"C:\Apps\other.exe";
        await fixture.Model.BrowseCommand.ExecuteAsync();
        Assert.Equal(2, fixture.Model.Draft.Rules.Count);
        Assert.Empty(fixture.Rig.Calls);
        Assert.Equal(1, fixture.Catalog.Running);
        Assert.Equal(1, fixture.Catalog.Installed);
    }

    [Fact]
    public async Task OpenPickerBlocksBackgroundCommandsAndCancelKeepsDraft()
    {
        await using var fixture = new Fixture();
        await fixture.Model.InitializeAsync();
        await fixture.Model.NewCommand.ExecuteAsync();
        await fixture.Model.SaveCommand.ExecuteAsync();
        var draft = fixture.Model.Draft;
        await fixture.Model.RunningCommand.ExecuteAsync();
        fixture.Model.Candidate = fixture.Model.Candidates[0];
        Assert.True(fixture.Model.ChooseCandidateCommand.CanExecute(null));
        Assert.False(fixture.Model.CanEdit);
        Assert.False(fixture.Model.CanSelectProfile);
        foreach (var command in new[] { fixture.Model.SaveCommand, fixture.Model.NewCommand,
            fixture.Model.ActivateCommand, fixture.Model.DeleteCommand, fixture.Model.BrowseCommand,
            fixture.Model.ReloadCommand, fixture.Model.InstalledCommand })
        {
            Assert.False(command.CanExecute(null));
            await command.ExecuteAsync();
        }
        await fixture.Model.ClosePickerCommand.ExecuteAsync();
        Assert.Same(draft, fixture.Model.Draft);
        Assert.Empty(draft!.Rules);
        Assert.Empty(fixture.Model.Candidates);
        Assert.False(fixture.Model.ChooseCandidateCommand.CanExecute(null));
        Assert.True(fixture.Model.CanEdit);
        Assert.Empty(fixture.Rig.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelOrNavigationDiscardsLateDiscoveryResults(bool navigate)
    {
        await using var fixture = new Fixture();
        await fixture.Model.InitializeAsync();
        await fixture.Model.NewCommand.ExecuteAsync();
        fixture.Catalog.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var discovery = fixture.Model.RunningCommand.ExecuteAsync();
        Assert.True(fixture.Model.IsWorking);
        if (navigate) await fixture.Model.SettingsCommand.ExecuteAsync();
        else await fixture.Model.ClosePickerCommand.ExecuteAsync();
        // Simulates a native enumeration that returns even after its token was cancelled.
        fixture.Catalog.Pending.SetResult(new ApplicationDiscoveryResult(
            [new("Late", @"C:\Apps\late.exe", "", null, new(OperationOutcome.Succeeded, "Discover", "Late", "Found"))], []));
        await discovery;
        Assert.False(fixture.Model.PickerOpen);
        Assert.False(fixture.Model.IsWorking);
        Assert.Empty(fixture.Model.Candidates);
        Assert.Contains("cancelled", fixture.Model.Message);
        Assert.Empty(fixture.Model.Draft!.Rules);
        Assert.Empty(fixture.Rig.Calls);
    }

    [Fact]
    public async Task DeclinedDiscardPreservesUnsavedEditsAndReloadReadsSavedState()
    {
        await using var fixture = new Fixture();
        await fixture.Model.InitializeAsync();
        await fixture.Model.NewCommand.ExecuteAsync();
        fixture.Model.Draft!.Name = "Saved";
        await fixture.Model.SaveCommand.ExecuteAsync();
        fixture.Model.Draft!.Name = "Unsaved";
        fixture.Dialogs.ConfirmResult = false;
        await fixture.Model.NewCommand.ExecuteAsync();
        await fixture.Model.ReloadCommand.ExecuteAsync();
        await fixture.Model.DeleteCommand.ExecuteAsync();
        Assert.Equal("Unsaved", fixture.Model.Draft.Name);
        Assert.True(fixture.Model.Draft.IsDirty);
        Assert.Single(fixture.Model.Profiles);
        fixture.Dialogs.ConfirmResult = true;
        await fixture.Model.ReloadCommand.ExecuteAsync();
        Assert.Equal("Saved", fixture.Model.Draft!.Name);
        Assert.False(fixture.Model.Draft.IsDirty);
    }

    [Fact]
    public async Task CorruptConfigurationIsReadOnlyAndCannotActivateBackup()
    {
        await using var fixture = new Fixture();
        await fixture.Store.SaveAsync(Configuration.Empty with { Profiles = [Profile.Create("Backup") with { Hotkey = "Ctrl+Alt+B" }] });
        await fixture.Store.SaveAsync(Configuration.Empty);
        await File.WriteAllTextAsync(fixture.Path, "broken");
        await fixture.Model.InitializeAsync();
        Assert.True(fixture.Model.RecoveryRequired);
        Assert.Empty(fixture.Hotkeys.Registered);
        Assert.False(fixture.Model.ActivateCommand.CanExecute(null));
        Assert.False(fixture.Model.SaveCommand.CanExecute(null));
        Assert.Equal("broken", await File.ReadAllTextAsync(fixture.Path));
    }

    [Fact]
    public async Task GlobalVetoAppliesImmediatelyButAllowingClosingWaitsForSuccessfulSave()
    {
        await using var fixture = new Fixture();
        await fixture.Model.InitializeAsync();
        fixture.Model.SettingsVeto = false;
        Assert.True(fixture.Rig.Coordinator.DisableAutomaticClosing);
        fixture.Commit.Fail = true;
        await fixture.Model.SaveSettingsCommand.ExecuteAsync();
        Assert.True(fixture.Rig.Coordinator.DisableAutomaticClosing);
        fixture.Commit.Fail = false;
        await fixture.Model.SaveSettingsCommand.ExecuteAsync();
        Assert.False(fixture.Rig.Coordinator.DisableAutomaticClosing);
        fixture.Model.SettingsVeto = true;
        Assert.True(fixture.Rig.Coordinator.DisableAutomaticClosing);
    }

    [Fact]
    public async Task ActivityOmitsArgumentsAndDoesNotDuplicateUnchangedSnapshots()
    {
        await using var fixture = new Fixture();
        var profile = Profile.Create("Test") with { Rules = [new(@"C:\Apps\sample.exe", ActivationAction.Launch, "secret-command-argument")] };
        await fixture.Store.SaveAsync(Configuration.Empty with { Profiles = [profile] });
        await fixture.Model.InitializeAsync();
        fixture.Rig.Launcher.Outcome = OperationOutcome.Warning;
        await fixture.Model.ActivateCommand.ExecuteAsync();
        Assert.Equal("Active with warnings", fixture.Model.Status);
        var count = fixture.Model.Activity.Count;
        await fixture.Model.RefreshAsync();
        Assert.Equal(count, fixture.Model.Activity.Count);
        Assert.DoesNotContain("secret-command-argument", await File.ReadAllTextAsync(System.IO.Path.Combine(fixture.Root, "activity.jsonl")));
    }

    [Fact]
    public async Task DiskLogsRotateWithinFiveMiB()
    {
        var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "SetupSwitch.LogTests", Guid.NewGuid().ToString("N"));
        try
        {
            var log = new ActivityLog(root);
            var entries = Enumerable.Range(0, 1200).Select(i => new ActivityEntry(DateTimeOffset.Now, "Test", "Test", "Fixture", "Warning", new string('x', 5000))).ToArray();
            Assert.Null(await log.AppendAsync(entries));
            var files = Directory.GetFiles(root);
            Assert.Equal(2, files.Length);
            Assert.True(files.Sum(file => new FileInfo(file).Length) <= 5 * 1024 * 1024);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public string Root { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "SetupSwitch.UiTests", Guid.NewGuid().ToString("N"));
        public string Path => System.IO.Path.Combine(Root, "configuration.json");
        public ToggleCommit Commit { get; } = new();
        public ConfigurationStore Store { get; }
        public CoordinatorRig Rig { get; } = new();
        public Dialogs Dialogs { get; } = new();
        public Catalog Catalog { get; } = new();
        public FakeHotkeyRegistration Hotkeys { get; } = new();
        public StartupRegistration Startup { get; } = new();
        public MainViewModel Model { get; }
        public Fixture()
        {
            Store = new(Path, Commit);
            Model = new(Store, Rig.Coordinator, Catalog,
                _ => Task.FromResult(new PowerPlanListResult([], new(OperationOutcome.Succeeded, "Plans", "Test", "Read"))),
                Dialogs, new ActivityLog(Root), Startup);
            Model.ConfigureHotkeys(Hotkeys);
        }
        public async ValueTask DisposeAsync()
        {
            await Model.ShutdownAsync();
            if (Directory.Exists(Root)) Directory.Delete(Root, true);
        }
    }
    private sealed class ToggleCommit : IAtomicFileCommit
    {
        public bool Fail { get; set; }
        public void Commit(string temporaryPath, string destinationPath, string backupPath)
        {
            if (Fail) throw new IOException("Fixture failure");
            new AtomicFileCommit().Commit(temporaryPath, destinationPath, backupPath);
        }
    }
    private sealed class StartupRegistration : IStartupRegistration
    {
        public StartupRegistrationState State { get; set; } = new(true, false, false, "Not registered");
        public int Writes { get; private set; }
        public bool FailWrite { get; set; }
        public Task<StartupRegistrationState> ReadAsync(CancellationToken token) => Task.FromResult(State);
        public Task<OperationResult> SetEnabledAsync(bool enabled, CancellationToken token)
        {
            Writes++;
            if (!FailWrite) State = new(true, enabled, enabled, enabled ? "Registered" : "Not registered");
            return Task.FromResult(new OperationResult(FailWrite ? OperationOutcome.Warning : OperationOutcome.Succeeded,
                "Startup", "Fixture", FailWrite ? "Fixture denied write" : "Saved"));
        }
    }
    private sealed class Dialogs : IDesktopDialogs
    {
        public string? File { get; set; }
        public bool ConfirmResult { get; set; } = true;
        public bool Confirm(string message, string title) => ConfirmResult;
        public string? PickExecutable() => File;
        public string? PickImport() => File;
        public string? PickExport() => File;
        public string? Review { get; private set; }
        public bool ReviewImport(string review) { Review = review; return ConfirmResult; }
    }
    private sealed class Catalog : IApplicationDiscovery
    {
        public TaskCompletionSource<ApplicationCandidate>? PendingFile { get; set; }
        public TaskCompletionSource<bool> FileEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Running { get; private set; }
        public int Installed { get; private set; }
        public TaskCompletionSource<ApplicationDiscoveryResult>? Pending { get; set; }
        public Task<ApplicationDiscoveryResult> RunningAsync(CancellationToken token) { Running++; return Pending?.Task ?? Task.FromResult(new ApplicationDiscoveryResult([Candidate(@"C:\Apps\sample.exe")], [])); }
        public Task<ApplicationDiscoveryResult> InstalledAsync(CancellationToken token) { Installed++; return Task.FromResult(new ApplicationDiscoveryResult([Candidate(@"C:\Apps\sample.exe")], [])); }
        public Task<ApplicationCandidate> SelectFileAsync(string path, CancellationToken token)
        {
            FileEntered.TrySetResult(true);
            return PendingFile?.Task ?? Task.FromResult(Candidate(path));
        }
        private static ApplicationCandidate Candidate(string path) => new("Fixture", path, "", null, new(OperationOutcome.Succeeded, "Discover", path, "Found"));
    }
}
