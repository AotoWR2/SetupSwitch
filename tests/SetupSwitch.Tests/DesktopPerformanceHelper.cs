using System.Text.Json;
using SetupSwitch.App.Services;
using SetupSwitch.App.ViewModels;
using SetupSwitch.Core;
using SetupSwitch.Windows;

namespace SetupSwitch.Tests;

// Explicit helper mode only, never invoked by VSTest. Uses the real WPF window,
// coordinator, monitor and native discovery, with all mutation boundaries disabled.
internal static class DesktopPerformanceHelper
{
    public static void Run(string root, bool verifyEditor = false, bool preview = false, string? previewScreen = null, bool displayMonitoring = false)
    {
        root = Path.GetFullPath(root);
        Directory.CreateDirectory(root);
        if (Directory.EnumerateFileSystemEntries(root).Any())
            throw new InvalidOperationException("Performance fixture requires a new empty directory.");
        var application = new System.Windows.Application
        {
            // Let the fixture observe Closed before ending its dispatcher. This prevents
            // Application.Shutdown from masking a broken explicit window-exit path.
            ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown
        };
        application.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
        {
            Source = new Uri("/SetupSwitch.App;component/Themes/Dark.xaml", UriKind.Relative)
        });
        application.Startup += async (_, _) =>
        {
            MainViewModel? model = null;
            SetupSwitch.App.MainWindow? window = null;
            var boundary = new ReadOnlyPlatform();
            var displays = new CountedDisplays();
            try
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(8));
                var store = new ConfigurationStore(Path.Combine(root, "configuration.json"));
                var missingRoot = Path.Combine(root, "nonexistent-targets");
                var profiles = Enumerable.Range(1, preview ? 6 : 20).Select(i => Profile.Create($"Measurement {i}"));
                var library = Configuration.Empty with { Profiles = [.. profiles] };
                library = library with { Profiles = library.Profiles.SetItem(0, library.Profiles[0] with
                {
                    Rules = [.. Enumerable.Range(0, preview ? 2 : 100).Select(i => new ApplicationRule(
                        Path.Combine(missingRoot, $"target-{i}.exe"), ActivationAction.None, Priority: Core.ProcessPriority.BelowNormal))]
                }) };
                if (displayMonitoring)
                {
                    var rules = Enumerable.Range(0, 32).Select(i => new DisplayActivationRule(
                        @"\\?\DISPLAY#PERFORMANCE-UNMATCHED-" + i, library.Profiles[0].Id)).ToArray();
                    library = library with { Settings = library.Settings with { DisplayRule = rules[0], AdditionalDisplayRules = [.. rules.Skip(1)] } };
                }
                if (!(await store.SaveAsync(library, deadline.Token)).Saved) throw new IOException("Fixture could not be saved.");
                var coordinator = new ProfileCoordinator(boundary, boundary, boundary);
                model = new MainViewModel(store, coordinator, new WindowsApplicationDiscovery(new WindowsProcesses()),
                    _ => Task.FromResult(new PowerPlanListResult([], new(OperationOutcome.Succeeded, "Plans", "Fixture", "No plan mutation"))),
                    preview ? new DesktopDialogs() : new NoDialogs(), new ActivityLog(root), displays: displayMonitoring || preview ? displays : null);
                window = new SetupSwitch.App.MainWindow(model) { ShowActivated = preview, ShowInTaskbar = preview };
                if (!preview && !verifyEditor) window.Opacity = 0;
                if (preview || verifyEditor)
                {
                    previewScreen ??= Environment.GetEnvironmentVariable("SETUPSWITCH_TEST_SCREEN");
                    if (verifyEditor && previewScreen is null)
                        previewScreen = System.Windows.Forms.Screen.PrimaryScreen?.DeviceName;
                    var screen = System.Windows.Forms.Screen.AllScreens.SingleOrDefault(s => s.DeviceName == previewScreen)
                        ?? throw new InvalidOperationException("Desktop preview requires an explicitly selected available monitor.");
                    window.Title = "SetupSwitch — isolated desktop preview";
                    window.WindowStartupLocation = System.Windows.WindowStartupLocation.Manual;
                    window.Left = screen.WorkingArea.Left + 60;
                    window.Top = screen.WorkingArea.Top + 60;
                }
                application.MainWindow = window;
                window.Show();
                // MainWindow's normal Loaded handler owns initialization. Do not initialize twice.
                while (!model.CanEdit) await Task.Delay(50, deadline.Token);
                if (verifyEditor) await DesktopEditorChecks.RunAsync(window, model);
                if (!preview)
                {
                    window.Hide();
                    await model.ActivateSavedProfileAsync(library.Profiles[0].Id);
                }
                if ((!preview && coordinator.Snapshot.ActiveProfile?.Rules.Length != 100) || boundary.MutationAttempts != 0)
                    throw new InvalidOperationException("Performance workload did not activate safely.");
                await WriteAsync(root, "ready.json", new
                {
                    ProcessId = Environment.ProcessId, Profiles = model.Profiles.Count,
                    ActiveRules = coordinator.Snapshot.ActiveProfile?.Rules.Length ?? 0, Hidden = !window.IsVisible,
                    DisplayRules = library.Settings.GetDisplayRules().Length,
                    Workload = preview ? "Inactive isolated desktop preview; mutation adapters reject all writes"
                        : "Real native discovery; 100 deliberately unmatched priority rules; mutation adapters reject all writes"
                });
                while (!await Task.Run(() => File.Exists(Path.Combine(root, "stop")), deadline.Token))
                    await Task.Delay(500, deadline.Token);
                await model.ShutdownAsync();
                await WriteAsync(root, "finished.json", new
                {
                    Scans = boundary.Scans, boundary.LastProcessCount, boundary.MutationAttempts,
                    DisplayReads = displays.Reads, DisplayFailures = displays.Failures,
                    ActivityEntries = model.Activity.Count,
                    LogBytes = Directory.EnumerateFiles(root, "activity*.jsonl*").Sum(p => new FileInfo(p).Length),
                    CleanupIncomplete = coordinator.Snapshot.CleanupIncomplete
                });
                if (boundary.MutationAttempts != 0) throw new InvalidOperationException("Forbidden mutation was attempted.");
            }
            catch (Exception ex)
            {
                Environment.ExitCode = 1;
                await WriteAsync(root, "error.json", new { Error = ex.GetType().Name, ex.Message });
            }
            finally
            {
                if (model is not null) await model.ShutdownAsync();
                if (window is not null)
                {
                    var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    window.Closed += (_, _) => closed.TrySetResult();
                    window.RequestExit();
                    await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    await WriteAsync(root, "closed.json", new { WindowClosed = true });
                }
                application.Shutdown(Environment.ExitCode);
            }
        };
        application.Run();
    }

    private static async Task WriteAsync(string root, string name, object value)
    {
        var path = Path.Combine(root, name);
        await File.WriteAllTextAsync(path + ".tmp", JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(path + ".tmp", path);
    }

    private sealed class CountedDisplays : IDisplayDiscovery
    {
        private readonly WindowsDisplayDiscovery native = new();
        public int Reads { get; private set; }
        public int Failures { get; private set; }
        public async Task<DisplaySnapshot> ReadAsync(CancellationToken token)
        {
            var snapshot = await native.ReadAsync(token);
            Reads++;
            if (snapshot.Result.Outcome != OperationOutcome.Succeeded) Failures++;
            return snapshot;
        }
    }

    private sealed class NoDialogs : IDesktopDialogs
    {
        public bool Confirm(string message, string title) => false;
        public string? PickExecutable() => null;
        public string? PickImport() => null;
        public string? PickExport() => null;
        public bool ReviewImport(string review) => false;
    }

    private sealed class ReadOnlyPlatform : IPowerPlans, IProcesses, IApplicationLauncher
    {
        private readonly WindowsProcesses native = new();
        private int scans, mutations;
        public int Scans => Volatile.Read(ref scans);
        public int MutationAttempts => Volatile.Read(ref mutations);
        public int LastProcessCount { get; private set; }
        public async Task<ProcessScan> ScanAsync(CancellationToken token)
        {
            var scan = await native.ScanAsync(token);
            LastProcessCount = scan.Processes.Length;
            Interlocked.Increment(ref scans);
            return scan;
        }
        private Exception Forbidden()
        {
            Interlocked.Increment(ref mutations);
            return new InvalidOperationException("Mutation is disabled in the performance fixture.");
        }
        public Task<PowerPlanReadResult> ReadActiveAsync(CancellationToken token) => Task.FromResult(
            new PowerPlanReadResult(Guid.Parse("d38a39d5-51f8-44c7-a1ca-6b4609c16cd2"), new(OperationOutcome.Succeeded, "Read", "Fixture", "Synthetic baseline; no power API used")));
        public Task<OperationResult> SetActiveAsync(Guid id, CancellationToken token) => throw Forbidden();
        public Task<PriorityReadResult> ReadPriorityAsync(ProcessTarget target, CancellationToken token) => native.ReadPriorityAsync(target, token);
        public Task<PriorityChangeResult> SetPriorityAsync(ProcessTarget target, Core.ProcessPriority priority, CancellationToken token) => throw Forbidden();
        public Task<OperationResult> RequestCloseAsync(ProcessTarget target, Func<bool> allowed, CancellationToken token) => throw Forbidden();
        public Task<ProcessStateResult> GetStateAsync(ProcessTarget target, CancellationToken token) => native.GetStateAsync(target, token);
        public Task<OperationResult> LaunchAsync(ApplicationRule rule, CancellationToken token) => throw Forbidden();
    }
}
