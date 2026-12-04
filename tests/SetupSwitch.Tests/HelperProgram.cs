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
        if (mode is "performance" or "performance-displays" or "editor-check" or "desktop-preview")
        {
            if (Environment.GetEnvironmentVariable("SETUPSWITCH_PERFORMANCE_TESTS") != "1") return;
            DesktopPerformanceHelper.Run(root, verifyEditor: mode == "editor-check", preview: mode == "desktop-preview",
                previewScreen: args.Length > 3 ? args[3] : null, displayMonitoring: mode == "performance-displays");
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
        Form? saveDialog = null;
        form.Shown += (_, _) => Ready();
        form.FormClosing += (_, e) =>
        {
            if (Done()) return;
            File.WriteAllText(Path.Combine(root, "close-count"), (++closingRequests).ToString());
            if (mode == "refuse") e.Cancel = true;
            if (mode == "save-dialog")
            {
                e.Cancel = true;
                if (saveDialog is not null) return;
                using var dialog = new Form
                {
                    Text = "SetupSwitch test document — save changes?",
                    StartPosition = FormStartPosition.Manual,
                    Location = new System.Drawing.Point(-20000, -20000),
                    ShowInTaskbar = false
                };
                dialog.Controls.Add(new Label { Text = "Save changes to this disposable test document?", AutoSize = true });
                var choices = new FlowLayoutPanel { Dock = DockStyle.Bottom };
                foreach (var choice in new[] { "Save", "Don't save", "Cancel" })
                {
                    var button = new Button { Text = choice, AutoSize = true };
                    button.Click += (_, _) => File.WriteAllText(Path.Combine(root, "dialog-choice"), choice);
                    choices.Controls.Add(button);
                }
                dialog.Controls.Add(choices);
                dialog.Shown += (_, _) => File.WriteAllText(Path.Combine(root, "dialog-open"), "");
                dialog.FormClosed += (_, _) => File.WriteAllText(Path.Combine(root, "dialog-closed"), "");
                saveDialog = dialog;
                try { dialog.ShowDialog(form); }
                finally { saveDialog = null; }
            }
        };
        using var timer = new System.Windows.Forms.Timer { Interval = 25 };
        timer.Tick += (_, _) =>
        {
            if (!Done()) return;
            if (mode == "placement")
                File.WriteAllText(Path.Combine(root, "placement.json"), JsonSerializer.Serialize(new
                {
                    form.Bounds.X, form.Bounds.Y, form.Bounds.Width, form.Bounds.Height,
                    Screen = Screen.FromControl(form).DeviceName
                }));
            // Fixture-owned cleanup only, after assertions (or the helper watchdog).
            // Never select a save/discard choice or send input to another application.
            if (saveDialog is not null) saveDialog.Close();
            else form.Close();
        };
        timer.Start();
        Application.Run(form);
    }
}
