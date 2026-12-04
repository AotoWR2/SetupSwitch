using SetupSwitch.App.Services;
using SetupSwitch.App.ViewModels;
using SetupSwitch.Core;

namespace SetupSwitch.Tests;

[Trait("Category", "Unit")]
public sealed class DesktopViewModelTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveAllRollsBackReservedShortcutsOnConflictOrWriteFailure(bool writeFailure)
    {
        await using var fixture = new Fixture();
        var a = Profile.Create("A") with { Hotkey = "Ctrl+Alt+A" };
        var b = Profile.Create("B") with { Hotkey = "Ctrl+Alt+B" };
        await fixture.Store.SaveAsync(Configuration.Empty with { Profiles = [a, b] });
        await fixture.Model.InitializeAsync(); await fixture.Model.EditCommand.ExecuteAsync();
        var originalBindings = fixture.Hotkeys.Registered.OrderBy(p => p.Key).ToArray();
        fixture.Model.Draft!.Hotkey = "Ctrl+Alt+C";
        fixture.Model.SelectedProfile = fixture.Model.Profiles[1];
        fixture.Model.Draft!.Hotkey = "Ctrl+Alt+D";
        if (writeFailure) fixture.Commit.Fail = true;
        else fixture.Hotkeys.Conflicts.Add("ALT+CTRL+D");
        await fixture.Model.SaveAllCommand.ExecuteAsync();
        Assert.Equal(originalBindings, fixture.Hotkeys.Registered.OrderBy(p => p.Key).ToArray());
        Assert.True(fixture.Model.HasUnsavedProfiles);
        Assert.Equal("Profiles", fixture.Model.Page);
        var saved = (await fixture.Store.LoadAsync()).Configuration!;
        Assert.Equal(a.Hotkey, saved.Profiles[0].Hotkey);
        Assert.Equal(b.Hotkey, saved.Profiles[1].Hotkey);
        Assert.Empty(fixture.Rig.Calls);
    }

    [Fact]
    public async Task MultipleDraftsSurviveSelectionAndSingleSaveUntilSaveAllReturnsToOverview()
    {
        await using var fixture = new Fixture();
        var a = Profile.Create("A"); var b = Profile.Create("B");
        await fixture.Store.SaveAsync(Configuration.Empty with { Profiles = [a, b] });
        await fixture.Model.InitializeAsync();
        await fixture.Model.EditCommand.ExecuteAsync();
        fixture.Model.Draft!.Name = "A edited";
        var firstDraft = fixture.Model.Draft;
        fixture.Model.SelectedProfile = fixture.Model.Profiles[1];
        fixture.Model.Draft!.Name = "B edited";
        fixture.Model.SelectedProfile = fixture.Model.Profiles[0];
        Assert.Same(firstDraft, fixture.Model.Draft);
        await fixture.Model.SaveCommand.ExecuteAsync();
        Assert.Equal("Profiles", fixture.Model.Page);
        var saved = (await fixture.Store.LoadAsync()).Configuration!;
        Assert.Equal("A edited", saved.Profiles[0].Name);
        Assert.Equal("B", saved.Profiles[1].Name);
        fixture.Model.SelectedProfile = fixture.Model.Profiles[1];
        Assert.Equal("B edited", fixture.Model.Draft!.Name);
        Assert.True(fixture.Model.HasUnsavedProfiles);
        await fixture.Model.SaveAllCommand.ExecuteAsync();
        Assert.Equal("Overview", fixture.Model.Page);
        Assert.False(fixture.Model.HasUnsavedProfiles);
        Assert.Equal("B edited", (await fixture.Store.LoadAsync()).Configuration!.Profiles[1].Name);
        Assert.Empty(fixture.Rig.Calls);
    }

    [Theory]
    [InlineData("write")]
    [InlineData("validation")]
    public async Task SaveAllFailurePreservesEveryDraftAndPreviousFile(string failure)
    {
        await using var fixture = new Fixture();
        var a = Profile.Create("A"); var b = Profile.Create("B");
        await fixture.Store.SaveAsync(Configuration.Empty with { Profiles = [a, b] });
        var bytes = await File.ReadAllBytesAsync(fixture.Path);
        await fixture.Model.InitializeAsync(); await fixture.Model.EditCommand.ExecuteAsync();
        fixture.Model.Draft!.Name = "A edited";
        fixture.Model.SelectedProfile = fixture.Model.Profiles[1];
        fixture.Model.Draft!.Name = failure == "validation" ? "" : "B edited";
        fixture.Commit.Fail = failure == "write";
        await fixture.Model.SaveAllCommand.ExecuteAsync();
        Assert.Equal(bytes, await File.ReadAllBytesAsync(fixture.Path));
        Assert.Equal("Profiles", fixture.Model.Page);
        Assert.True(fixture.Model.HasUnsavedProfiles);
        fixture.Model.SelectedProfile = fixture.Model.Profiles[0];
        Assert.Equal("A edited", fixture.Model.Draft!.Name);
        Assert.Empty(fixture.Rig.Calls);
    }

    [Fact]
    public async Task TabDepartureWarnsForHiddenDraftAndReorderPersistsWithoutApplyingProfiles()
    {
        await using var fixture = new Fixture();
        var a = Profile.Create("A"); var b = Profile.Create("B");
        await fixture.Store.SaveAsync(Configuration.Empty with { Profiles = [a, b] });
        await fixture.Model.InitializeAsync(); await fixture.Model.EditCommand.ExecuteAsync();
        fixture.Model.Draft!.Name = "Unsaved A";
        fixture.Model.SelectedProfile = fixture.Model.Profiles[1];
        fixture.Dialogs.ConfirmResult = false;
        await fixture.Model.SettingsCommand.ExecuteAsync();
        Assert.Equal("Profiles", fixture.Model.Page);
        Assert.False(fixture.Model.ConfirmDiscardAll());
        fixture.Dialogs.ConfirmResult = true;
        await fixture.Model.SettingsCommand.ExecuteAsync();
        Assert.False(fixture.Model.ShowProfileActions);
        Assert.False(fixture.Model.HasUnsavedProfiles);
        await fixture.Model.ProfilesCommand.ExecuteAsync();
        Assert.True(fixture.Model.ShowProfileActions);
        await fixture.Model.MoveProfileAsync(b.Id, a.Id);
        Assert.Equal(b.Id, (await fixture.Store.LoadAsync()).Configuration!.Profiles[0].Id);
        Assert.Empty(fixture.Rig.Calls);
    }

    [Fact]
    public async Task FallbackFirstStillDefersToSpecificRowsAndInactiveIsSeparatePerMonitor()
    {
        await using var fixture = new Fixture();
        var profiles = Enumerable.Range(1, 5).Select(i => Profile.Create("Profile " + i)).ToArray();
        await fixture.Store.SaveAsync(Configuration.Empty with { Profiles = [.. profiles] });
        await fixture.Model.InitializeAsync();
        await Add(DisplayMappingDraft.Other, profiles[2].Id, TvPath); // Deliberately first.
        await Add(profiles[0].Id.ToString(), profiles[3].Id, TvPath);
        await Add(profiles[1].Id.ToString(), profiles[4].Id, TvPath);
        await Add(DisplayMappingDraft.Inactive, profiles[0].Id, TvPath);
        await Add(DisplayMappingDraft.Other, profiles[1].Id, @"\\?\DISPLAY#DESK");
        await fixture.Model.SaveSettingsCommand.ExecuteAsync();
        var rules = (await fixture.Store.LoadAsync()).Configuration!.Settings.GetDisplayRules();
        Assert.Equal(2, rules.Length);
        Assert.Equal(profiles[3].Id, rules[0].Resolve(profiles[0].Id));
        Assert.Equal(profiles[4].Id, rules[0].Resolve(profiles[1].Id));
        Assert.Equal(profiles[2].Id, rules[0].Resolve(profiles[4].Id));
        Assert.Equal(profiles[0].Id, rules[0].Resolve(null));
        Assert.Equal(profiles[1].Id, rules[1].Resolve(profiles[0].Id));
        Assert.Null(rules[1].Resolve(null));
        await fixture.Model.InitializeAsync();
        Assert.Equal(5, fixture.Model.DisplayMappings.Count);
        Assert.False(fixture.Model.HasUnsavedSettings);
        Assert.Empty(fixture.Rig.Calls);
        async Task Add(string source, Guid target, string device)
        {
            await fixture.Model.AddDisplayMappingCommand.ExecuteAsync();
            var row = fixture.Model.SelectedDisplayMapping!;
            row.SourceKey = source; row.TargetProfileId = target; row.DevicePath = device;
        }
    }

    [Fact]
    public async Task LegacyFallbackBecomesSeparateOtherAndInactiveRowsWithoutImmediateWrites()
    {
        await using var fixture = new Fixture();
        var profile = Profile.Create("TV");
        await fixture.Store.SaveAsync(Configuration.Empty with { Profiles = [profile], Settings = new(DisplayRule: new(TvPath, profile.Id)) });
        var before = await File.ReadAllBytesAsync(fixture.Path);
        await fixture.Model.InitializeAsync();
        Assert.Equal(2, fixture.Model.DisplayMappings.Count);
        Assert.Contains(fixture.Model.DisplayMappings, m => m.SourceKey == DisplayMappingDraft.Other);
        Assert.Contains(fixture.Model.DisplayMappings, m => m.SourceKey == DisplayMappingDraft.Inactive);
        Assert.Equal(before, await File.ReadAllBytesAsync(fixture.Path));
        Assert.False(fixture.Model.HasUnsavedSettings);
        await fixture.Model.SaveSettingsCommand.ExecuteAsync();
        var rule = (await fixture.Store.LoadAsync()).Configuration!.Settings.DisplayRule!;
        Assert.False(rule.FallbackIncludesInactive);
        Assert.Equal(profile.Id, rule.Resolve(null));
        Assert.Equal(profile.Id, rule.Resolve(Guid.NewGuid()));
        Assert.Empty(fixture.Rig.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeletingProfileCleansAllDisplayRowsOnlyAfterSuccessfulSave(bool failSave)
    {
        await using var fixture = new Fixture();
        var removed = Profile.Create("Removed"); var source = Profile.Create("Source"); var target = Profile.Create("Target");
        await fixture.Store.SaveAsync(Configuration.Empty with { Profiles = [removed, source, target],
            Settings = new(DisplayRule: new(TvPath, removed.Id) { Mappings = [new(removed.Id, source.Id), new(source.Id, target.Id)] }) });
        await fixture.Model.InitializeAsync();
        var fallback = fixture.Model.DisplayMappings.Single(m => m.SourceKey == DisplayMappingDraft.Other);
        fallback.TargetProfileId = target.Id; // Preserve this unrelated unsaved edit.
        fixture.Commit.Fail = failSave;
        await fixture.Model.DeleteCommand.ExecuteAsync();
        Assert.Equal(failSave ? 3 : 2, (await fixture.Store.LoadAsync()).Configuration!.Profiles.Length);
        Assert.Contains(fallback, fixture.Model.DisplayMappings);
        Assert.Equal(target.Id, fallback.TargetProfileId);
        Assert.Equal(failSave ? 4 : 2, fixture.Model.DisplayMappings.Count);
        Assert.Empty(fixture.Rig.Calls);
    }

    [Fact]
    public async Task FlatDisplayMappingsSaveMultipleMonitorsAndRejectDuplicates()
    {
        await using var fixture = new Fixture();
        var first = Profile.Create("TV"); var second = Profile.Create("Desk");
        await fixture.Store.SaveAsync(Configuration.Empty with { Profiles = [first, second] });
        await fixture.Model.InitializeAsync();
        await fixture.Model.AddDisplayMappingCommand.ExecuteAsync();
        var tv = fixture.Model.SelectedDisplayMapping!;
        tv.SourceKey = DisplayMappingDraft.Other; tv.TargetProfileId = first.Id; tv.DevicePath = TvPath;
        await fixture.Model.AddDisplayMappingCommand.ExecuteAsync();
        var desk = fixture.Model.SelectedDisplayMapping!;
        desk.SourceKey = DisplayMappingDraft.Inactive; desk.TargetProfileId = second.Id; desk.DevicePath = @"\\?\DISPLAY#DELL#fixture";
        await fixture.Model.SaveSettingsCommand.ExecuteAsync();
        Assert.Equal(2, (await fixture.Store.LoadAsync()).Configuration!.Settings.GetDisplayRules().Length);
        Assert.False(fixture.Model.HasUnsavedSettings);
        await fixture.Model.InitializeAsync();
        Assert.Equal(2, fixture.Model.DisplayMappings.Count);
        var duplicate = fixture.Model.DisplayMappings[1];
        duplicate.DevicePath = TvPath; duplicate.SourceKey = DisplayMappingDraft.Other;
        await fixture.Model.SaveSettingsCommand.ExecuteAsync();
        Assert.Contains("Only one mapping", fixture.Model.Message);
        Assert.Equal(2, (await fixture.Store.LoadAsync()).Configuration!.Settings.GetDisplayRules().Length);
        fixture.Model.SelectedDisplayMapping = duplicate;
        await fixture.Model.RemoveDisplayMappingCommand.ExecuteAsync();
        await fixture.Model.SaveSettingsCommand.ExecuteAsync();
        Assert.Single((await fixture.Store.LoadAsync()).Configuration!.Settings.GetDisplayRules());
        Assert.Empty(fixture.Rig.Calls);
    }

    [Fact]
    public async Task DisplayHistoryTracksDisconnectReconnectAndRestartWithoutActivatingProfiles()
    {
        await using var fixture = new Fixture();
        await fixture.Model.InitializeAsync();
        fixture.Displays.Present = true;
        await fixture.Model.CheckDisplayConnectionAsync(TimeSpan.Zero);
        var tv = Assert.Single(fixture.Model.Displays);
        Assert.True(tv.IsConnected);
        await fixture.Model.AddDisplayMappingCommand.ExecuteAsync();
        fixture.Model.SelectedDisplayMapping!.DevicePath = tv.DevicePath;
        fixture.Displays.Fail = true;
        await fixture.Model.RefreshDisplaysCommand.ExecuteAsync();
        Assert.Null(Assert.Single(fixture.Model.Displays).IsConnected);
        fixture.Displays.Fail = false;
        fixture.Displays.Present = false;
        fixture.Model.NotifyDisplayConnectionsChanged();
        await fixture.Model.CheckDisplayConnectionAsync(TimeSpan.FromSeconds(2));
        Assert.False(Assert.Single(fixture.Model.Displays).IsConnected);
        Assert.Equal(tv.DevicePath, fixture.Model.SelectedDisplayMapping!.DevicePath);
        await fixture.Model.InitializeAsync();
        Assert.Null(Assert.Single(fixture.Model.Displays).IsConnected);
        fixture.Displays.Present = true;
        await fixture.Model.RefreshDisplaysCommand.ExecuteAsync();
        Assert.True(Assert.Single(fixture.Model.Displays).IsConnected);
        Assert.Equal(tv.DevicePath, Assert.Single(fixture.Model.Displays).DevicePath);
        Assert.Null(fixture.Rig.Coordinator.Snapshot.ActiveProfile);
        Assert.Empty(fixture.Rig.Calls);
        Assert.Equal(0, fixture.Startup.Writes);
    }

    private const string TvPath = @"\\?\DISPLAY#TCL9653#fixture";

    [Fact]
    public async Task DisplayMappingUsesActiveProfileAtArrivalAndSavedMappingsOnly()
    {
        await using var fixture = new Fixture();
        var idle = Profile.Create("Idle"); var gaming = Profile.Create("Gaming");
        var tv = Profile.Create("Entertainment TV"); var tvGaming = Profile.Create("TV Gaming");
        await fixture.Store.SaveAsync(Configuration.Empty with { Profiles = [idle, gaming, tv, tvGaming],
            Settings = new(DisplayRule: new(TvPath, tv.Id) { Mappings = [new(idle.Id, tv.Id), new(gaming.Id, tvGaming.Id)] }) });
        await fixture.Model.InitializeAsync();
        Assert.False(fixture.Model.HasUnsavedSettings);
        fixture.Model.DisplayMappings[1].TargetProfileId = tv.Id; // An unsaved draft must not change behavior.
        Assert.True(fixture.Model.HasUnsavedSettings);
        await fixture.Model.ActivateSavedProfileAsync(idle.Id);
        await fixture.Model.CheckDisplayConnectionAsync(TimeSpan.Zero);
        await fixture.Model.CheckDisplayConnectionAsync(TimeSpan.FromSeconds(2));
        fixture.Displays.Present = true;
        await fixture.Model.CheckDisplayConnectionAsync(TimeSpan.FromSeconds(3));
        await fixture.Model.ActivateSavedProfileAsync(gaming.Id);
        await fixture.Model.CheckDisplayConnectionAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(tvGaming.Id, fixture.Rig.Coordinator.Snapshot.ActiveProfile?.Id);
        fixture.Model.DisplayMappings[1].SourceProfileId = idle.Id;
        await fixture.Model.SaveSettingsCommand.ExecuteAsync();
        Assert.Contains("Only one mapping", fixture.Model.Message);
        Assert.Equal(gaming.Id, (await fixture.Store.LoadAsync()).Configuration!.Settings.DisplayRule!.Mappings[1].SourceProfileId);
    }

    [Fact]
    public async Task DisplayRuleSavesWithoutActivationThenActivatesOnlyOnStableArrival()
    {
        await using var fixture = new Fixture();
        var profile = Profile.Create("TV");
        await fixture.Store.SaveAsync(Configuration.Empty with { Profiles = [profile] });
        await fixture.Model.InitializeAsync();
        await fixture.Model.AddDisplayMappingCommand.ExecuteAsync();
        fixture.Model.SelectedDisplayMapping!.DevicePath = TvPath;
        fixture.Model.SelectedDisplayMapping.SourceKey = DisplayMappingDraft.Inactive;
        fixture.Model.SelectedDisplayMapping.TargetProfileId = profile.Id;
        fixture.Commit.Fail = true;
        await fixture.Model.SaveSettingsCommand.ExecuteAsync();
        await fixture.Model.CheckDisplayConnectionAsync(TimeSpan.Zero);
        Assert.Equal(1, fixture.Displays.Reads); // History discovery is read-only even with automation off.
        Assert.Null(fixture.Rig.Coordinator.Snapshot.ActiveProfile);
        fixture.Commit.Fail = false;
        await fixture.Model.SaveSettingsCommand.ExecuteAsync();
        Assert.Null(fixture.Rig.Coordinator.Snapshot.ActiveProfile);
        Assert.Equal(profile.Id, (await fixture.Store.LoadAsync()).Configuration!.Settings.DisplayRule!.InactiveProfileId);
        fixture.Displays.Present = true;
        await Poll(0); await Poll(2); // Already connected on enable: no activation.
        Assert.Null(fixture.Rig.Coordinator.Snapshot.ActiveProfile);
        fixture.Displays.Present = false;
        await Poll(3); await Poll(5);
        fixture.Displays.Present = true;
        await Poll(6); await Poll(8);
        Assert.Equal(profile.Id, fixture.Rig.Coordinator.Snapshot.ActiveProfile?.Id);
        await fixture.Model.DeactivateCommand.ExecuteAsync();
        await Poll(9); await Poll(11);
        Assert.Null(fixture.Rig.Coordinator.Snapshot.ActiveProfile); // Manual deactivation stays respected.
        await fixture.Model.DeleteCommand.ExecuteAsync();
        Assert.Null((await fixture.Store.LoadAsync()).Configuration!.Settings.DisplayRule);
        Assert.Empty(fixture.Model.DisplayMappings);
        Task Poll(int seconds) => fixture.Model.CheckDisplayConnectionAsync(TimeSpan.FromSeconds(seconds));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedManualDisplayRefreshRequiresFreshBaselineBeforeActivation(bool throws)
    {
        await using var fixture = new Fixture();
        var profile = Profile.Create("TV");
        await fixture.Store.SaveAsync(Configuration.Empty with { Profiles = [profile], Settings = new(DisplayRule: new(TvPath, profile.Id)) });
        await fixture.Model.InitializeAsync();
        await Poll(0); await Poll(2);
        fixture.Displays.Present = true;
        await Poll(3); // Arrival is settling when the manual read fails.
        fixture.Displays.Fail = !throws;
        if (throws)
        {
            fixture.Displays.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture.Displays.Pending.SetException(new IOException("Fixture discovery failure"));
        }
        await fixture.Model.RefreshDisplaysCommand.ExecuteAsync();
        fixture.Displays.Fail = false;
        fixture.Displays.Pending = null;
        await Poll(5); await Poll(7);
        Assert.Null(fixture.Rig.Coordinator.Snapshot.ActiveProfile);
        fixture.Displays.Present = false;
        await Poll(8); await Poll(10);
        fixture.Displays.Present = true;
        await Poll(11); await Poll(13);
        Assert.Equal(profile.Id, fixture.Rig.Coordinator.Snapshot.ActiveProfile?.Id);
        Task Poll(int seconds) => fixture.Model.CheckDisplayConnectionAsync(TimeSpan.FromSeconds(seconds));
    }

    [Fact]
    public async Task DisplayRuleRejectsLateReadAfterResetAndDoesNotReadAfterShutdown()
    {
        await using var fixture = new Fixture();
        var profile = Profile.Create("TV");
        await fixture.Store.SaveAsync(Configuration.Empty with { Profiles = [profile], Settings = new(DisplayRule: new(TvPath, profile.Id)) });
        await fixture.Model.InitializeAsync();
        await fixture.Model.CheckDisplayConnectionAsync(TimeSpan.Zero);
        await fixture.Model.CheckDisplayConnectionAsync(TimeSpan.FromSeconds(2));
        fixture.Displays.Present = true;
        await fixture.Model.CheckDisplayConnectionAsync(TimeSpan.FromSeconds(3));
        fixture.Displays.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var read = fixture.Model.CheckDisplayConnectionAsync(TimeSpan.FromSeconds(5));
        fixture.Model.ResetDisplayTrigger();
        fixture.Displays.Pending.SetResult(fixture.Displays.Snapshot);
        await read;
        fixture.Displays.Pending = null;
        await fixture.Model.CheckDisplayConnectionAsync(TimeSpan.FromSeconds(6));
        await fixture.Model.CheckDisplayConnectionAsync(TimeSpan.FromSeconds(8));
        Assert.Null(fixture.Rig.Coordinator.Snapshot.ActiveProfile);
        await fixture.Model.ShutdownAsync();
        var count = fixture.Displays.Reads;
        await fixture.Model.CheckDisplayConnectionAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(count, fixture.Displays.Reads);
    }

    [Fact]
    public async Task RemovingAccidentalRuleAndEditingRemainingRulePersistsWithoutSystemActions()
    {
        await using var fixture = new Fixture();
        await fixture.Model.InitializeAsync();
        await fixture.Model.NewCommand.ExecuteAsync();
        await fixture.Model.AddRuleCommand.ExecuteAsync();
        var kept = fixture.Model.SelectedRule!;
        kept.ExecutablePath = @"C:\Apps\sample.exe";
        kept.Action = ActivationAction.Launch;
        kept.Priority = ProcessPriority.AboveNormal;
        await fixture.Model.AddRuleCommand.ExecuteAsync();
        Assert.True(fixture.Model.RemoveRuleCommand.CanExecute(null));
        await fixture.Model.RemoveRuleCommand.ExecuteAsync();
        Assert.Same(kept, Assert.Single(fixture.Model.Draft!.Rules));
        Assert.False(fixture.Model.RemoveRuleCommand.CanExecute(null));
        await fixture.Model.SaveCommand.ExecuteAsync();
        var saved = Assert.Single(fixture.Model.SelectedProfile!.Profile.Rules);
        Assert.Equal(ActivationAction.Launch, saved.Action);
        Assert.Equal(ProcessPriority.AboveNormal, saved.Priority);
        Assert.Empty(fixture.Rig.Calls);
    }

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
    public async Task RecoveryAllowsBackupExportWithoutOverwritingRecoveryFilesOrEnablingActions()
    {
        await using var fixture = new Fixture();
        var saved = Configuration.Empty with { Profiles = [Profile.Create("Backup profile")] };
        await fixture.Store.SaveAsync(saved);
        await fixture.Store.SaveAsync(saved);
        await File.WriteAllTextAsync(fixture.Path, "damaged configuration");
        var backup = await File.ReadAllBytesAsync(fixture.Path + ".bak");
        await fixture.Model.InitializeAsync();
        Assert.True(fixture.Model.RecoveryRequired);
        Assert.Equal(fixture.Path, fixture.Model.DataPath);
        Assert.False(fixture.Model.ImportCommand.CanExecute(null));
        Assert.False(fixture.Model.SaveCommand.CanExecute(null));
        Assert.False(fixture.Model.ActivateCommand.CanExecute(null));
        Assert.True(fixture.Model.ExportCommand.CanExecute(null));
        foreach (var protectedPath in new[] { fixture.Path, fixture.Path + ".bak" })
        {
            fixture.Dialogs.File = protectedPath;
            await fixture.Model.ExportCommand.ExecuteAsync();
            Assert.Contains("separate", fixture.Model.Message);
        }
        fixture.Dialogs.File = System.IO.Path.Combine(fixture.Root, "recovered-profiles.json");
        await fixture.Model.ExportCommand.ExecuteAsync();
        Assert.Contains("valid backup", fixture.Dialogs.LastConfirmation);
        Assert.Equal("Backup profile", Assert.Single(ProfileTransfer.Parse(await File.ReadAllBytesAsync(fixture.Dialogs.File)).Profiles).Name);
        Assert.Equal("damaged configuration", await File.ReadAllTextAsync(fixture.Path));
        Assert.Equal(backup, await File.ReadAllBytesAsync(fixture.Path + ".bak"));
        Assert.True(fixture.Model.RecoveryRequired);
        Assert.Contains("recovery is still required", fixture.Model.Message);
        Assert.Empty(fixture.Rig.Calls);
        Assert.Equal(0, fixture.Startup.Writes);
        Assert.Empty(fixture.Hotkeys.Registered);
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
        Assert.Single(fixture.Model.Profiles); // New unsaved drafts stay reachable in the editor list.
        Assert.False(File.Exists(fixture.Path));
        Assert.Contains("Name", fixture.Model.Message);
        fixture.Model.Draft.Name = "Focus";
        await fixture.Model.SaveCommand.ExecuteAsync();
        Assert.Single(fixture.Model.Profiles);
        fixture.Commit.Fail = true;
        fixture.Model.Draft!.Name = "Unsaved";
        await fixture.Model.SaveCommand.ExecuteAsync();
        Assert.Equal("Unsaved", fixture.Model.Profiles[0].Name);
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
        if (navigate) Assert.Null(fixture.Model.Draft); // Confirmed tab departure discards the new draft.
        else Assert.Empty(fixture.Model.Draft!.Rules);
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
        await fixture.Model.BackCommand.ExecuteAsync();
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

    [Theory]
    [InlineData("startup")]
    [InlineData("default")]
    [InlineData("closing")]
    public async Task ExitAndReloadProtectUnsavedSettingsWithoutAffectingProfileNavigation(string setting)
    {
        await using var fixture = new Fixture();
        var profile = Profile.Create("Saved");
        await fixture.Store.SaveAsync(Configuration.Empty with { Profiles = [profile] });
        await fixture.Model.InitializeAsync();
        if (setting == "startup") fixture.Model.StartupEnabled = true;
        if (setting == "default") fixture.Model.DefaultProfileId = profile.Id;
        if (setting == "closing") fixture.Model.SettingsVeto = false;
        fixture.Dialogs.ConfirmResult = false;
        Assert.True(fixture.Model.ConfirmDiscard()); // A profile-only switch keeps settings edits.
        Assert.Null(fixture.Dialogs.LastConfirmation);
        Assert.False(fixture.Model.ConfirmDiscardAll());
        Assert.Contains("settings changes", fixture.Dialogs.LastConfirmation);
        await fixture.Model.ReloadCommand.ExecuteAsync();
        Assert.Equal(setting == "startup", fixture.Model.StartupEnabled);
        Assert.Equal(setting == "default" ? profile.Id : (Guid?)null, fixture.Model.DefaultProfileId);
        Assert.Equal(setting != "closing", fixture.Model.SettingsVeto);
        fixture.Model.Draft!.Name = "Unsaved profile";
        Assert.False(fixture.Model.ConfirmDiscardAll());
        Assert.Contains("profile and settings changes", fixture.Dialogs.LastConfirmation);
        fixture.Dialogs.ConfirmResult = true;
        await fixture.Model.ReloadCommand.ExecuteAsync();
        fixture.Dialogs.ConfirmResult = false;
        Assert.True(fixture.Model.ConfirmDiscardAll()); // Reload discarded both drafts.
        Assert.Equal("Saved", fixture.Model.Draft!.Name);
        Assert.False(fixture.Model.StartupEnabled);
        Assert.Null(fixture.Model.DefaultProfileId);
        Assert.True(fixture.Model.SettingsVeto);
        Assert.Equal(0, fixture.Startup.Writes);
        Assert.Empty(fixture.Rig.Calls);
    }

    [Theory]
    [InlineData("save")]
    [InlineData("duplicate")]
    [InlineData("delete")]
    public async Task ProfileEditsRetainUnsavedSettingsWithoutPersistingThem(string operation)
    {
        await using var fixture = new Fixture();
        var first = Profile.Create("First");
        var second = Profile.Create("Second");
        await fixture.Store.SaveAsync(Configuration.Empty with { Profiles = [first, second] });
        await fixture.Model.InitializeAsync();
        fixture.Model.DefaultProfileId = second.Id;
        fixture.Model.StartupEnabled = true;
        fixture.Model.SettingsVeto = false;
        // Selection controls clear their two-way value when the item collection resets.
        fixture.Model.Profiles.CollectionChanged += (_, e) =>
        {
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
                fixture.Model.DefaultProfileId = null;
        };
        if (operation == "save") await fixture.Model.SaveCommand.ExecuteAsync();
        if (operation == "duplicate") await fixture.Model.DuplicateCommand.ExecuteAsync();
        if (operation == "delete") await fixture.Model.DeleteCommand.ExecuteAsync();
        Assert.Equal(second.Id, fixture.Model.DefaultProfileId);
        Assert.True(fixture.Model.StartupEnabled);
        Assert.False(fixture.Model.SettingsVeto);
        Assert.Equal(Configuration.Empty.Settings, (await fixture.Store.LoadAsync()).Configuration!.Settings);
        Assert.Equal(0, fixture.Startup.Writes);
        Assert.Empty(fixture.Rig.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeletingUnsavedDefaultClearsItsSelectionOnlyAfterSuccessfulSave(bool failSave)
    {
        await using var fixture = new Fixture();
        var profile = Profile.Create("Pending default");
        await fixture.Store.SaveAsync(Configuration.Empty with { Profiles = [profile] });
        await fixture.Model.InitializeAsync();
        fixture.Model.DefaultProfileId = profile.Id;
        fixture.Commit.Fail = failSave;
        await fixture.Model.DeleteCommand.ExecuteAsync();
        Assert.Equal(failSave ? profile.Id : (Guid?)null, fixture.Model.DefaultProfileId);
        Assert.Equal(failSave ? 1 : 0, fixture.Model.Profiles.Count);
        Assert.Null((await fixture.Store.LoadAsync()).Configuration!.Settings.DefaultProfileId);
        Assert.Empty(fixture.Rig.Calls);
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
        Assert.False(fixture.Model.HasUnsavedSettings);
        var notices = new List<string>();
        fixture.Model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(fixture.Model.SettingsNotice)) notices.Add(fixture.Model.SettingsNotice);
        };
        fixture.Model.SettingsVeto = false;
        Assert.True(fixture.Model.HasUnsavedSettings);
        Assert.StartsWith("Unsaved settings", notices.Last());
        Assert.True(fixture.Rig.Coordinator.DisableAutomaticClosing);
        fixture.Commit.Fail = true;
        await fixture.Model.SaveSettingsCommand.ExecuteAsync();
        Assert.True(fixture.Model.HasUnsavedSettings);
        Assert.True(fixture.Rig.Coordinator.DisableAutomaticClosing);
        fixture.Commit.Fail = false;
        await fixture.Model.SaveSettingsCommand.ExecuteAsync();
        Assert.False(fixture.Model.HasUnsavedSettings);
        Assert.Equal("No unsaved settings changes.", notices.Last());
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
        public DisplayCatalog Displays { get; } = new();
        public MainViewModel Model { get; }
        public Fixture()
        {
            Store = new(Path, Commit);
            Model = new(Store, Rig.Coordinator, Catalog,
                _ => Task.FromResult(new PowerPlanListResult([], new(OperationOutcome.Succeeded, "Plans", "Test", "Read"))),
                Dialogs, new ActivityLog(Root), Startup, Displays);
            Model.ConfigureHotkeys(Hotkeys);
        }
        public async ValueTask DisposeAsync()
        {
            await Model.ShutdownAsync();
            if (Directory.Exists(Root)) Directory.Delete(Root, true);
        }
    }
    private sealed class DisplayCatalog : IDisplayDiscovery
    {
        public bool Present { get; set; }
        public bool Fail { get; set; }
        public int Reads { get; private set; }
        public TaskCompletionSource<DisplaySnapshot>? Pending { get; set; }
        public DisplaySnapshot Snapshot => new(Present ? [new(TvPath, "Beyond TV")] : [], new(Fail ? OperationOutcome.Warning : OperationOutcome.Succeeded, "Read", "Fixture", "Read"));
        public Task<DisplaySnapshot> ReadAsync(CancellationToken token)
        { Reads++; return Pending?.Task ?? Task.FromResult(Snapshot); }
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
        public string? LastConfirmation { get; private set; }
        public bool Confirm(string message, string title) { LastConfirmation = message; return ConfirmResult; }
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
