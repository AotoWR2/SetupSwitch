using System.Drawing;
using System.Windows.Forms;
using SetupSwitch.App.ViewModels;

namespace SetupSwitch.App.Services;

public sealed class TrayIcon : IDisposable
{
    private readonly NotifyIcon icon;
    private readonly ContextMenuStrip menu = new();
    private readonly MainViewModel model;
    private readonly Action open;
    private readonly Action exit;
    private bool disposed;

    public TrayIcon(MainViewModel model, Action open, Action exit)
    {
        this.model = model; this.open = open; this.exit = exit;
        icon = new NotifyIcon { Text = "SetupSwitch", Icon = SystemIcons.Application, ContextMenuStrip = menu };
        menu.Opening += OnOpening;
        icon.DoubleClick += OnDoubleClick;
        try { icon.Visible = true; }
        catch { Dispose(); throw; }
    }

    private void OnDoubleClick(object? sender, EventArgs e) => open();
    private void OnOpening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        foreach (ToolStripItem item in menu.Items.Cast<ToolStripItem>().ToArray()) item.Dispose();
        menu.Items.Clear();
        menu.Items.Add(new ToolStripMenuItem($"{model.ActiveName} · {model.Status}") { Enabled = false });
        menu.Items.Add("Open", null, (_, _) => open());
        var profiles = new ToolStripMenuItem("Activate saved profile") { Enabled = model.CanActivateSavedProfile && model.Profiles.Count > 0 };
        foreach (var row in model.Profiles)
        {
            var item = new ToolStripMenuItem(row.Name) { Tag = row.Profile.Id };
            item.Click += ActivateProfile;
            profiles.DropDownItems.Add(item);
        }
        menu.Items.Add(profiles);
        var deactivate = new ToolStripMenuItem("Deactivate") { Enabled = model.DeactivateCommand.CanExecute(null) };
        deactivate.Click += (_, _) => model.DeactivateCommand.Execute(null);
        menu.Items.Add(deactivate);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => exit());
    }

    private async void ActivateProfile(object? sender, EventArgs e)
    {
        if (sender is not ToolStripMenuItem { Tag: Guid id }) return;
        try { await model.ActivateSavedProfileAsync(id); }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            open();
            System.Windows.MessageBox.Show($"Activation could not finish ({ex.GetType().Name}). Review Activity before retrying.", "SetupSwitch");
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        icon.Visible = false;
        icon.DoubleClick -= OnDoubleClick;
        menu.Opening -= OnOpening;
        icon.Dispose(); menu.Dispose();
    }
}
