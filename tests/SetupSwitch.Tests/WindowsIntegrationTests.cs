using System.Diagnostics;
using System.Text.Json;
using SetupSwitch.Core;
using SetupSwitch.Windows;

namespace SetupSwitch.Tests;

public sealed class WindowsIntegrationFactAttribute : FactAttribute
{
    public WindowsIntegrationFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("SETUPSWITCH_INTEGRATION_TESTS") != "1")
            Skip = "Set SETUPSWITCH_INTEGRATION_TESTS=1 and select tests/integration.runsettings.";
    }
}

public sealed class PowerIntegrationFactAttribute : FactAttribute
{
    public PowerIntegrationFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("SETUPSWITCH_POWER_TESTS") != "1")
            Skip = "Real power-plan mutation requires SETUPSWITCH_POWER_TESTS=1 and tests/power.runsettings.";
    }
}

[CollectionDefinition("Native helpers", DisableParallelization = true)]
public sealed class NativeHelperCollection { }

[Collection("Native helpers")]
[Trait("Category", "WindowsIntegration")]
public sealed class WindowsIntegrationTests
{
    [WindowsIntegrationFact]
    public async Task NativeLaunchPlacesDisposableWindowOnEachConnectedDisplay()
    {
        var snapshot = await new WindowsDisplayDiscovery().ReadAsync(default);
        Assert.Equal(OperationOutcome.Succeeded, snapshot.Result.Outcome);
        Assert.NotEmpty(snapshot.Displays);
        var destinations = new HashSet<string>();
        foreach (var display in snapshot.Displays)
        {
            await using var helper = await Helper.PrepareAsync();
            var launcher = new WindowsApplicationLauncher(new WindowsProcesses(new FakeProcessAccess()));
            var result = await launcher.LaunchAsync(new(helper.Executable, ActivationAction.Launch,
                $"--setupswitch-test-helper \"{helper.Root}\" placement", helper.Root)
                { TargetDisplayPath = display.DevicePath }, default);
            // Attach even on a failed placement so finally still closes the launched fixture.
            await helper.AttachAsync();
            Assert.True(result.Outcome == OperationOutcome.Succeeded, result.Reason);
            await File.WriteAllTextAsync(Path.Combine(helper.Root, "stop"), "");
            await helper.Process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            using var placement = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(helper.Root, "placement.json")));
            var bounds = placement.RootElement;
            var screenName = bounds.GetProperty("Screen").GetString()!;
            var screen = System.Windows.Forms.Screen.AllScreens.Single(s => s.DeviceName == screenName);
            Assert.True(screen.WorkingArea.Contains(new System.Drawing.Rectangle(
                bounds.GetProperty("X").GetInt32(), bounds.GetProperty("Y").GetInt32(),
                bounds.GetProperty("Width").GetInt32(), bounds.GetProperty("Height").GetInt32())));
            Assert.True(destinations.Add(screenName), "Distinct display identities must place windows on distinct screens.");
        }
    }

    [WindowsIntegrationFact]
    public async Task NativeCoordinatorSwitchReapplyDeactivateAndExitRestoreHelperPriority()
    {
        await using var helper = await Helper.StartAsync("no-window");
        var processes = new WindowsProcesses(new SingleTargetAccess(helper.Process.Id));
        var target = helper.Target;
        var original = await processes.ReadPriorityAsync(target, default);
        Assert.NotNull(original.Priority);
        var calls = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var power = new FakeCoordinatorPower(calls);
        await using var coordinator = new ProfileCoordinator(power, processes, new FakeCoordinatorLauncher(calls));
        var first = Profile.Create("Native A") with
        {
            Rules = [new(helper.Executable, ActivationAction.None, Priority: ProcessPriority.BelowNormal)]
        };
        var second = Profile.Create("Native B") with
        {
            Rules = [new(helper.Executable, ActivationAction.None, Priority: ProcessPriority.Idle)]
        };
        try
        {
            foreach (var profile in new[] { first, second, second })
            {
                Assert.Equal(TransitionOutcome.Completed, (await coordinator.ActivateAsync(profile)).Outcome);
                Assert.Equal(profile.Rules[0].Priority, (await processes.ReadPriorityAsync(target, default)).Priority);
            }
            await coordinator.DeactivateAsync();
            Assert.Equal(original.Priority, (await processes.ReadPriorityAsync(target, default)).Priority);
            Assert.Equal(0, coordinator.Snapshot.PendingPriorityRestorations);
            await coordinator.ActivateAsync(first);
            await coordinator.ExitAsync();
            Assert.Equal(original.Priority, (await processes.ReadPriorityAsync(target, default)).Priority);
            Assert.False(coordinator.Snapshot.CleanupIncomplete);
            Assert.Empty(power.Writes);
            Assert.DoesNotContain(calls, call => call.StartsWith("launch"));
            Assert.False(helper.Process.HasExited);
        }
        finally
        {
            try { await coordinator.ExitAsync(); }
            finally { await processes.SetPriorityAsync(target, original.Priority!.Value, default); }
        }
    }

    [WindowsIntegrationFact]
    public async Task NativePowerPlansCanBeReadWithoutMutation()
    {
        var plans = new WindowsPowerPlans();
        var original = await plans.ReadActiveAsync(default);
        Assert.NotNull(original.PlanId);
        var list = await plans.EnumerateAsync(default);
        Assert.Equal(OperationOutcome.Succeeded, list.Result.Outcome);
        Assert.Contains(list.Plans, plan => plan.Id == original.PlanId);
    }

    [WindowsIntegrationFact]
    public async Task NativeReadOnlyHandleDeniesPriorityWriteWithoutChangingHelper()
    {
        await using var helper = await Helper.StartAsync("no-window");
        var processes = new WindowsProcesses(new ReadOnlyAccess());
        var original = await processes.ReadPriorityAsync(helper.Target, default);
        Assert.NotNull(original.Priority);
        var requested = original.Priority == ProcessPriority.BelowNormal ? ProcessPriority.Normal : ProcessPriority.BelowNormal;
        var denied = await processes.SetPriorityAsync(helper.Target, requested, default);
        Assert.Equal(OperationOutcome.Warning, denied.Result.Outcome);
        Assert.Contains("error 5", denied.Result.Reason);
        Assert.Equal(original.Priority, denied.PreviousPriority);
        Assert.True(denied.MayHaveChanged); // Conservatively retain the baseline even on refused native writes.
        Assert.Equal(original.Priority, (await processes.ReadPriorityAsync(helper.Target, default)).Priority);
    }

    [WindowsIntegrationFact]
    public async Task LocalShortcutPreservesTargetAndReportsUnsupportedTargets()
    {
        await using var helper = await Helper.PrepareAsync();
        var discovery = new WindowsApplicationDiscovery(new WindowsProcesses());
        var link = Path.Combine(helper.Root, "fixture.lnk");
        ShortcutFixture.Write(link, helper.Executable, "--literal & %PATH%", helper.Root);
        var candidate = await discovery.SelectFileAsync(link, default);
        Assert.Equal(helper.Executable, candidate.ExecutablePath);
        Assert.Equal("--literal & %PATH%", candidate.Arguments);
        Assert.Equal(helper.Root, candidate.WorkingDirectory);
        Assert.Equal(OperationOutcome.Succeeded, candidate.Result.Outcome);
        ShortcutFixture.Write(link, Path.Combine(helper.Root, "document.txt"), "", helper.Root);
        Assert.Null((await discovery.SelectFileAsync(link, default)).ExecutablePath);
        await File.WriteAllTextAsync(link, "corrupt shortcut");
        Assert.Equal(OperationOutcome.Warning, (await discovery.SelectFileAsync(link, default)).Result.Outcome);
    }

    [WindowsIntegrationFact]
    public async Task NativePriorityRoundTripAndStaleIdentityAreSafe()
    {
        await using var helper = await Helper.StartAsync("no-window");
        var processes = new WindowsProcesses();
        var target = helper.Target;
        var original = await processes.ReadPriorityAsync(target, default);
        Assert.NotNull(original.Priority);
        try
        {
            var changed = await processes.SetPriorityAsync(target, ProcessPriority.BelowNormal, default);
            Assert.Equal(OperationOutcome.Succeeded, changed.Result.Outcome);
            Assert.Equal(original.Priority, changed.PreviousPriority);
            var stale = target with { Identity = target.Identity with { CreationTime = target.Identity.CreationTime + 1 } };
            Assert.False((await processes.SetPriorityAsync(stale, ProcessPriority.AboveNormal, default)).MayHaveChanged);
            Assert.Equal(ProcessPriority.BelowNormal, (await processes.ReadPriorityAsync(target, default)).Priority);
        }
        finally
        {
            var restored = await processes.SetPriorityAsync(target, original.Priority!.Value, default);
            Assert.Contains(restored.Result.Outcome, new[] { OperationOutcome.Succeeded, OperationOutcome.Skipped });
        }
        Assert.Equal(original.Priority, (await processes.ReadPriorityAsync(target, default)).Priority);
    }

    [WindowsIntegrationFact]
    public async Task NativeCloseExitsAcceptingHelper()
    {
        await using var helper = await Helper.StartAsync("accept");
        var results = await new GracefulCloseStage(new WindowsProcesses(), new OperationClock())
            .ExecuteAsync([helper.Executable], true, () => false, default);
        Assert.True(results.Any(r => r.Reason == "Original process exited."),
            string.Join(Environment.NewLine, results.Where(r => r.Target == helper.Executable)));
        await helper.Process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
    }

    [WindowsIntegrationFact]
    public async Task NativeCloseRefusalLeavesHelperAliveAndSendsOnlyOnce()
    {
        await using var helper = await Helper.StartAsync("refuse");
        var results = await new GracefulCloseStage(new WindowsProcesses(), new OperationClock())
            .ExecuteAsync([helper.Executable], true, () => false, default);
        Assert.False(helper.Process.HasExited);
        Assert.Equal("1", await File.ReadAllTextAsync(Path.Combine(helper.Root, "close-count")));
        Assert.Contains(results, r => r.Reason.Contains("still running"));
    }

    [WindowsIntegrationFact]
    public async Task NativeCloseLeavesModalSavePromptOpenWithoutConfirmingOrRetrying()
    {
        await using var helper = await Helper.StartAsync("save-dialog");
        var processes = new WindowsProcesses(new SingleTargetAccess(helper.Process.Id));
        var results = await new GracefulCloseStage(processes, new OperationClock())
            .ExecuteAsync([helper.Executable], true, () => false, default)
            .WaitAsync(TimeSpan.FromSeconds(15));
        Assert.False(helper.Process.HasExited);
        Assert.True(File.Exists(Path.Combine(helper.Root, "dialog-open")));
        Assert.False(File.Exists(Path.Combine(helper.Root, "dialog-closed")));
        Assert.False(File.Exists(Path.Combine(helper.Root, "dialog-choice")));
        Assert.Equal("1", await File.ReadAllTextAsync(Path.Combine(helper.Root, "close-count")));
        var result = Assert.Single(results);
        Assert.Equal(OperationOutcome.Warning, result.Outcome);
        Assert.Contains("still running", result.Reason);
    }

    [WindowsIntegrationFact]
    public async Task NativeNoWindowCloseLeavesHelperAlive()
    {
        await using var helper = await Helper.StartAsync("no-window");
        var result = await new WindowsProcesses().RequestCloseAsync(helper.Target, () => true, default);
        Assert.Equal(OperationOutcome.Warning, result.Outcome);
        Assert.False(helper.Process.HasExited);
    }

    [WindowsIntegrationFact]
    public async Task NativeScanSeparatesSameBasenameAndLaunchDoesNotDuplicate()
    {
        await using var first = await Helper.StartAsync("no-window");
        await using var second = await Helper.StartAsync("no-window");
        var processes = new WindowsProcesses();
        var scan = await processes.ScanAsync(default);
        Assert.Contains(scan.Processes, p => p.Identity == first.Target.Identity && p.ExecutablePath == first.Executable);
        Assert.Contains(scan.Processes, p => p.Identity == second.Target.Identity && p.ExecutablePath == second.Executable);
        var launch = await new WindowsApplicationLauncher(processes).LaunchAsync(new(first.Executable, ActivationAction.Launch), default);
        Assert.Equal(OperationOutcome.Skipped, launch.Outcome);
        var original = await processes.ReadPriorityAsync(second.Target, default);
        var wrongPath = first.Target with { ExecutablePath = second.Executable };
        Assert.False((await processes.SetPriorityAsync(wrongPath, ProcessPriority.AboveNormal, default)).MayHaveChanged);
        Assert.Equal(original.Priority, (await processes.ReadPriorityAsync(second.Target, default)).Priority);
    }

    [WindowsIntegrationFact]
    public async Task DirectLaunchPreservesLiteralArgumentsAndWorkingDirectory()
    {
        await using var helper = await Helper.PrepareAsync();
        // Restrict enumeration to the fixture to keep unrelated host access denials out of this launch test.
        // Native process enumeration and conservative denials are covered separately.
        var processes = new WindowsProcesses(new FakeProcessAccess());
        var result = await new WindowsApplicationLauncher(processes).LaunchAsync(
            new(helper.Executable, ActivationAction.Launch,
                $"--setupswitch-test-helper \"{helper.Root}\" no-window \"hello world\" \"&\" \"%PATH%\" \"|\"", helper.Root), default);
        Assert.Equal(OperationOutcome.Succeeded, result.Outcome);
        await helper.AttachAsync();
        var args = JsonSerializer.Deserialize<string[]>(await File.ReadAllTextAsync(Path.Combine(helper.Root, "ready.json")))!;
        Assert.Equal(["hello world", "&", "%PATH%", "|"], args[3..]);
        Assert.False(helper.Process.HasExited);
    }

    [WindowsIntegrationFact]
    public async Task DiscoveryReportsManualMissingAndUnsupportedTargets()
    {
        await using var helper = await Helper.StartAsync("no-window");
        var discovery = new WindowsApplicationDiscovery(new WindowsProcesses());
        var manual = await discovery.SelectFileAsync(helper.Executable, default);
        Assert.Equal(OperationOutcome.Succeeded, manual.Result.Outcome);
        var missing = await discovery.SelectFileAsync(Path.Combine(helper.Root, "missing.exe"), default);
        Assert.Equal(OperationOutcome.Warning, missing.Result.Outcome);
        Assert.NotNull(missing.ExecutablePath);
        var unsupported = await discovery.SelectFileAsync("shell:AppsFolder\\AppId", default);
        Assert.Null(unsupported.ExecutablePath);
        var running = await discovery.RunningAsync(default);
        Assert.Contains(running.Applications, a => a.ExecutablePath == helper.Executable);
        var installed = await discovery.InstalledAsync(default);
        Assert.All(installed.Applications.Where(a => a.ExecutablePath is not null),
            a => Assert.NotNull(ConfigurationValidator.NormalizeLocalPath(a.ExecutablePath, true)));
    }

    // Restrict both discovery and handle opening to the disposable test process.
    private sealed class SingleTargetAccess(int targetPid) : IProcessAccess
    {
        private readonly NativeProcessAccess native = new();
        public int CurrentPid => native.CurrentPid;
        public int CurrentSessionId => native.CurrentSessionId;
        public string CurrentUserSid => native.CurrentUserSid;
        public IReadOnlyList<int> EnumerateProcessIds() => [targetPid];
        public int ReadSessionId(int pid) => native.ReadSessionId(pid);
        public IProcessHandle Open(int pid, bool forPriorityWrite) => pid == targetPid
            ? native.Open(pid, forPriorityWrite)
            : throw new InvalidOperationException("Test attempted to open an unrelated process.");
    }

    private sealed class ReadOnlyAccess : IProcessAccess
    {
        private readonly NativeProcessAccess native = new();
        public int CurrentPid => native.CurrentPid;
        public int CurrentSessionId => native.CurrentSessionId;
        public string CurrentUserSid => native.CurrentUserSid;
        public IReadOnlyList<int> EnumerateProcessIds() => native.EnumerateProcessIds();
        public int ReadSessionId(int pid) => native.ReadSessionId(pid);
        public IProcessHandle Open(int pid, bool forPriorityWrite) => native.Open(pid, false);
    }

    private sealed class Helper : IAsyncDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "SetupSwitch.Helpers", Guid.NewGuid().ToString("N"));
        public string Executable => Path.Combine(Root, "SetupSwitch.Tests.exe");
        public Process Process { get; private set; } = null!;
        public ProcessTarget Target => new(new(Process.Id, Process.StartTime.ToUniversalTime().ToFileTimeUtc()), Executable);

        public static Task<Helper> PrepareAsync()
        {
            var helper = new Helper();
            Directory.CreateDirectory(helper.Root);
            foreach (var file in Directory.GetFiles(AppContext.BaseDirectory))
                File.Copy(file, Path.Combine(helper.Root, Path.GetFileName(file)));
            return Task.FromResult(helper);
        }

        public static async Task<Helper> StartAsync(string mode)
        {
            var helper = await PrepareAsync();
            try
            {
                var start = new ProcessStartInfo(helper.Executable) { UseShellExecute = false, WorkingDirectory = helper.Root };
                start.ArgumentList.Add("--setupswitch-test-helper");
                start.ArgumentList.Add(helper.Root);
                start.ArgumentList.Add(mode);
                helper.Process = Process.Start(start)!;
                await helper.WaitReadyAsync();
                return helper;
            }
            catch { await helper.DisposeAsync(); throw; }
        }

        public async Task AttachAsync()
        {
            await WaitReadyAsync();
            var candidates = Process.GetProcessesByName("SetupSwitch.Tests");
            try
            {
                foreach (var candidate in candidates)
                {
                    try
                    {
                        if (candidate.MainModule?.FileName == Executable) { Process = candidate; return; }
                    }
                    catch (System.ComponentModel.Win32Exception) { }
                }
                throw new InvalidOperationException("Helper could not be located.");
            }
            finally { foreach (var candidate in candidates) if (candidate != Process) candidate.Dispose(); }
        }

        private async Task WaitReadyAsync()
        {
            var deadline = Stopwatch.StartNew();
            while (!File.Exists(Path.Combine(Root, "ready.json")))
            {
                if (deadline.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException("Helper did not become ready.");
                await Task.Delay(25);
            }
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await File.WriteAllTextAsync(Path.Combine(Root, "stop"), "");
                if (Process is not null)
                    await Process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(35));
            }
            finally
            {
                Process?.Dispose();
                // Helpers also self-exit after 30 seconds if the test host is interrupted.
                // Preserve data if files are still in use; never terminate a process for cleanup.
                try { Directory.Delete(Root, true); }
                catch (IOException) { }
            }
        }
    }
}

[Trait("Category", "OSChanging")]
[Trait("Feature", "Power")]
public sealed class PowerIntegrationTests
{
    [PowerIntegrationFact]
    public async Task ExistingPlanRoundTripRestoresOriginal()
    {
        var plans = new WindowsPowerPlans();
        var original = await plans.ReadActiveAsync(default);
        Assert.NotNull(original.PlanId);
        var available = await plans.EnumerateAsync(default);
        Assert.Equal(OperationOutcome.Succeeded, available.Result.Outcome);
        var destination = available.Plans.FirstOrDefault(p => p.Id != original.PlanId);
        Assert.NotNull(destination); // Requires two existing plans; never creates a fixture plan.
        try
        {
            Assert.Equal(OperationOutcome.Succeeded, (await plans.SetActiveAsync(destination.Id, default)).Outcome);
            Assert.Equal(destination.Id, (await plans.ReadActiveAsync(default)).PlanId);
        }
        finally
        {
            Assert.Equal(OperationOutcome.Succeeded, (await plans.SetActiveAsync(original.PlanId!.Value, default)).Outcome);
        }
        Assert.Equal(original.PlanId, (await plans.ReadActiveAsync(default)).PlanId);
    }
}
