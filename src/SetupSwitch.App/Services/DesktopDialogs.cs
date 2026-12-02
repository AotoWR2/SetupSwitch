using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace SetupSwitch.App.Services;

public interface IDesktopDialogs
{
    bool Confirm(string message, string title);
    string? PickExecutable();
    string? PickImport();
    string? PickExport();
    bool ReviewImport(string review);
}

public sealed class DesktopDialogs : IDesktopDialogs
{
    public string? PickImport()
    {
        var picker = new OpenFileDialog { Title = "Import profiles", Filter = "Profile JSON|*.json", CheckFileExists = true };
        return picker.ShowDialog(Application.Current.MainWindow) == true ? picker.FileName : null;
    }
    public string? PickExport()
    {
        var picker = new SaveFileDialog { Title = "Export saved profiles", Filter = "Profile JSON|*.json",
            FileName = "SetupSwitch-profiles.json", DefaultExt = ".json", AddExtension = true, OverwritePrompt = true };
        return picker.ShowDialog(Application.Current.MainWindow) == true ? picker.FileName : null;
    }
    public bool ReviewImport(string review)
    {
        var window = new Window { Title = "Review profile import", Owner = Application.Current.MainWindow,
            Width = 780, Height = 620, MinWidth = 480, MinHeight = 350,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Application.Current.MainWindow.Background,
            Foreground = Application.Current.MainWindow.Foreground };
        var layout = new DockPanel { Margin = new Thickness(24) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var confirm = new Button { Content = "Import copies" };
        confirm.Click += (_, _) => window.DialogResult = true;
        buttons.Children.Add(cancel); buttons.Children.Add(confirm);
        DockPanel.SetDock(buttons, Dock.Bottom); layout.Children.Add(buttons);
        layout.Children.Add(new TextBox { Text = review, IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 0, 0, 16) });
        window.Content = layout;
        return window.ShowDialog() == true;
    }
    public bool Confirm(string message, string title) =>
        MessageBox.Show(Application.Current.MainWindow, message, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
    public string? PickExecutable()
    {
        var picker = new OpenFileDialog
        {
            Title = "Choose an application", Filter = "Applications and shortcuts|*.exe;*.lnk",
            CheckFileExists = true, Multiselect = false
        };
        return picker.ShowDialog(Application.Current.MainWindow) == true ? picker.FileName : null;
    }
}
