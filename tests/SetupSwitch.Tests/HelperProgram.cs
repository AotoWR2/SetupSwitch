using System.Text.Json;
using System.Windows.Forms;

namespace SetupSwitch.Tests;

// The test assembly doubles as a disposable desktop helper; VSTest never invokes this entry point.
internal static class HelperProgram
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length < 3 || args[0] != "--setupswitch-test-helper") return;
        var root = args[1];
        var mode = args[2];
        if (mode == "performance")
        {
            if (Environment.GetEnvironmentVariable("SETUPSWITCH_PERFORMANCE_TESTS") != "1") return;
            DesktopPerformanceHelper.Run(root);
            return;
        }
        if (mode == "instance-probe" && args.Length == 5)
        {
            using var instance = new SetupSwitch.Windows.SingleInstance(args[3]);
            instance.NotifyExisting(startupLaunch: args[4] == "startup");
            File.WriteAllText(Path.Combine(root, "instance-result"), instance.IsPrimary ? "primary" : "secondary");
            return;
        }
        var started = Environment.TickCount64;
        void Ready()
        {
            File.WriteAllText(Path.Combine(root, "ready.tmp"), JsonSerializer.Serialize(args));
            File.Move(Path.Combine(root, "ready.tmp"), Path.Combine(root, "ready.json"));
        }
        bool Done() => File.Exists(Path.Combine(root, "stop")) || Environment.TickCount64 - started > 30000;
        if (mode == "no-window")
        {
            Ready();
            while (!Done()) Thread.Sleep(25);
            return;
        }
        using var form = new Form
        {
            Text = "SetupSwitch disposable test helper",
            ShowInTaskbar = true,
            StartPosition = FormStartPosition.Manual,
            Location = new System.Drawing.Point(-20000, -20000)
        };
        var closingRequests = 0;
        form.Shown += (_, _) => Ready();
        form.FormClosing += (_, e) =>
        {
            if (Done()) return;
            File.WriteAllText(Path.Combine(root, "close-count"), (++closingRequests).ToString());
            if (mode == "refuse") e.Cancel = true;
        };
        using var timer = new System.Windows.Forms.Timer { Interval = 25 };
        timer.Tick += (_, _) => { if (Done()) form.Close(); };
        timer.Start();
        Application.Run(form);
    }
}
