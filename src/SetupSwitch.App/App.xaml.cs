using System.Windows;
using System.IO;
using SetupSwitch.App.Services;
using SetupSwitch.App.ViewModels;
using SetupSwitch.Core;
using SetupSwitch.Windows;

namespace SetupSwitch.App;

public partial class App : Application
{
    private SingleInstance? instance;
    private Mutex? installerMarker;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            instance = new SingleInstance();
            if (!instance.IsPrimary)
            {
                instance.NotifyExisting(e.Args.Contains("--startup", StringComparer.Ordinal));
                Shutdown();
                return;
            }
            // A plain session-local marker is readable by the installer, unlike .NET's
            // user-scoped single-instance name. No ownership or application actions attach to it.
            installerMarker = new Mutex(false, @"Local\SetupSwitch.Installer.v1");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"SetupSwitch could not verify its running instance ({ex.GetType().Name}). Close any existing instance and retry.", "Startup problem");
            Shutdown(1);
            return;
        }
        var processes = new WindowsProcesses();
        var power = new WindowsPowerPlans();
        var coordinator = new ProfileCoordinator(power, processes, new WindowsApplicationLauncher(processes));
        var model = new MainViewModel(new(ConfigurationStore.DefaultPath), coordinator,
            new WindowsApplicationDiscovery(processes), power.EnumerateAsync, new DesktopDialogs(),
            new(Path.GetDirectoryName(ConfigurationStore.DefaultPath)!), new WindowsStartupRegistration(Environment.ProcessPath), new WindowsDisplayDiscovery());
        var startupLaunch = e.Args.Contains("--startup", StringComparer.Ordinal);
        var window = new MainWindow(model, startupLaunch);
        if (startupLaunch) { window.ShowActivated = false; window.ShowInTaskbar = false; window.WindowState = WindowState.Minimized; }
        MainWindow = window;
        instance.Listen(() =>
        {
            if (!Dispatcher.HasShutdownStarted)
                Dispatcher.BeginInvoke(new Action(() => { if (!Dispatcher.HasShutdownStarted) window.OpenWindow(); }));
        });
        window.Show();
    }
    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        if (MainWindow is MainWindow window) window.BeginSessionEnding();
        // Do not cancel logout/shutdown, block its notification, or prompt about drafts.
        base.OnSessionEnding(e);
    }
    protected override void OnExit(ExitEventArgs e)
    {
        instance?.Dispose();
        installerMarker?.Dispose();
        base.OnExit(e);
    }
}
