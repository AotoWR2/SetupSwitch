using System.Windows;
using System.ComponentModel;
using System.Windows.Threading;
using System.Windows.Input;
using SetupSwitch.App.ViewModels;
using SetupSwitch.App.Services;
using System.Windows.Interop;
using SetupSwitch.Windows;

namespace SetupSwitch.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel model;
    private readonly bool startupLaunch;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private bool closing, allowClose;
    private bool exitRequested, loaded;
    private bool sessionEnding;
    private readonly System.Diagnostics.Stopwatch displayClock = System.Diagnostics.Stopwatch.StartNew();
    public Task SessionCleanup { get; private set; } = Task.CompletedTask;
    private TrayIcon? tray;
    private HwndSource? hotkeySource;
    private IInputElement? pickerReturnFocus;
    public MainWindow(MainViewModel model, bool startupLaunch = false)
    {
        InitializeComponent();
        this.model = model;
        this.startupLaunch = startupLaunch;
        DataContext = model;
        Loaded += OnLoaded; Closing += OnClosing; timer.Tick += OnTick;
        Closed += (_, _) => { timer.Stop(); tray?.Dispose(); hotkeySource?.RemoveHook(OnWindowMessage); };
    }
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        model.ConfigureHotkeys(new WindowsHotkeyRegistration(handle));
        hotkeySource = HwndSource.FromHwnd(handle);
        hotkeySource.AddHook(OnWindowMessage);
    }
    private nint OnWindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0312) // WM_HOTKEY
        {
            handled = true;
            model.HandleHotkey(wParam.ToInt32());
        }
        if (message == 0x007E) model.NotifyDisplayConnectionsChanged(); // WM_DISPLAYCHANGE, including while hidden in the tray.
        if (message == 0x0218) { model.ResetDisplayTrigger(); model.NotifyDisplayConnectionsChanged(); } // WM_POWERBROADCAST
        return 0;
    }
    public void OpenWindow()
    {
        if (closing) return;
        ShowInTaskbar = true;
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }
    public void RequestExit()
    {
        exitRequested = true;
        Close();
    }
    public void BeginSessionEnding()
    {
        if (sessionEnding) return;
        sessionEnding = true;
        closing = true;
        allowClose = true;
        timer.Stop();
        tray?.Dispose();
        hotkeySource?.RemoveHook(OnWindowMessage);
        SessionCleanup = ObserveSessionCleanupAsync();
    }
    private async Task ObserveSessionCleanupAsync()
    {
        try { await model.ShutdownAsync().ConfigureAwait(false); }
        catch (Exception ex)
        {
            // No prompts during logout and no unobserved background failure. The OS may
            // terminate the process before either restoration or diagnostics completes.
            System.Diagnostics.Trace.WriteLine($"SetupSwitch session cleanup failed ({ex.GetType().Name}).");
        }
    }
    private void OnExitClick(object sender, RoutedEventArgs e) => RequestExit();
    private Point profileDragOrigin;
    private Guid? draggedProfile;
    private void OnProfileDragStart(object sender, MouseButtonEventArgs e)
    {
        profileDragOrigin = e.GetPosition(this);
        draggedProfile = ProfileAt(sender, e.OriginalSource)?.Profile.Id;
    }
    private static ProfileRow? ProfileAt(object sender, object source) =>
        sender is System.Windows.Controls.ListBox list && source is DependencyObject element &&
        System.Windows.Controls.ItemsControl.ContainerFromElement(list, element) is System.Windows.Controls.ListBoxItem item
            ? item.DataContext as ProfileRow : null;
    private void OnProfileDragMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || draggedProfile is not { } id || !model.CanEdit) return;
        var delta = e.GetPosition(this) - profileDragOrigin;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        draggedProfile = null;
        DragDrop.DoDragDrop((DependencyObject)sender, new DataObject("SetupSwitch.ProfileOrder", id), DragDropEffects.Move);
    }
    private async void OnProfileDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData("SetupSwitch.ProfileOrder") is not Guid source || ProfileAt(sender, e.OriginalSource) is not { } target) return;
        e.Handled = true;
        try { await model.MoveProfileAsync(source, target.Profile.Id); }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"Profile reorder failed: {ex.GetType().Name}"); }
    }
    private void OnProfileSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (sender is not System.Windows.Controls.ListBox list || model is null || closing) return;
        if (Equals(list.SelectedItem, model.SelectedProfile)) return;
        // Selection is a request: let the model accept it or retain the unsaved draft
        // before synchronizing the view. A two-way binding cannot express rejection.
        model.SelectedProfile = list.SelectedItem as ProfileRow;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (closing) return;
            if (!Equals(list.SelectedItem, model.SelectedProfile))
                list.SetCurrentValue(System.Windows.Controls.Primitives.Selector.SelectedItemProperty, model.SelectedProfile);
        }));
    }
    private void OnPickerVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if ((bool)e.NewValue)
        {
            pickerReturnFocus = Keyboard.FocusedElement;
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (PickerSearch.IsVisible) PickerSearch.Focus();
            }));
        }
        else if (pickerReturnFocus is UIElement { IsVisible: true, IsEnabled: true } previous)
        {
            previous.Focus();
            pickerReturnFocus = null;
        }
    }
    private void OnPickerKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        model.ClosePickerCommand.Execute(null);
        e.Handled = true;
    }
    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (loaded) return;
        loaded = true;
        try { tray = new TrayIcon(model, OpenWindow, RequestExit); }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"The tray icon is unavailable ({ex.GetType().Name}). Closing this window will exit instead.", "Tray unavailable");
        }
        if (startupLaunch && tray is not null) Hide();
        else if (startupLaunch) OpenWindow();
        try
        {
            await model.InitializeAsync();
            if (!closing) timer.Start();
            var applied = await model.ApplyStartupAsync(startupLaunch);
            if (startupLaunch && !applied && !closing) OpenWindow();
        }
        catch (OperationCanceledException) when (closing) { }
        catch (Exception ex) when (closing) { System.Diagnostics.Trace.WriteLine($"SetupSwitch load interrupted during exit ({ex.GetType().Name})."); }
        catch (Exception ex) { OpenWindow(); MessageBox.Show(this, $"SetupSwitch could not load ({ex.GetType().Name}). Check the data folder and restart.", "Startup problem"); }
    }
    private async void OnTick(object? sender, EventArgs e)
    {
        try { await model.RefreshAsync(); if (!closing) await model.CheckDisplayConnectionAsync(displayClock.Elapsed); }
        catch (Exception ex) { timer.Stop(); if (!closing) MessageBox.Show(this, $"Status updates stopped ({ex.GetType().Name}). Exit and restart SetupSwitch.", "Status problem"); }
    }
    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (allowClose) return;
        e.Cancel = true;
        if (closing) return;
        if (!exitRequested && tray is not null) { Hide(); return; }
        if (!model.ConfirmDiscardAll()) { exitRequested = false; OpenWindow(); return; }
        closing = true; timer.Stop();
        try
        {
            var result = await model.ShutdownAsync();
            if (!sessionEnding && result.Snapshot.CleanupIncomplete)
                MessageBox.Show(this, "Some settings could not be restored before exit. Review the local activity log. Restoration after process exit is not guaranteed.", "Restoration incomplete", MessageBoxButton.OK, MessageBoxImage.Warning);
            // Shutdown may already be complete (for example after another exit path).
            // Always leave the current Closing event before requesting the final close.
            if (!sessionEnding) { allowClose = true; await Dispatcher.InvokeAsync(Close); }
        }
        catch (Exception ex)
        {
            if (!sessionEnding)
            {
                MessageBox.Show(this, $"Exit cleanup failed ({ex.GetType().Name}). Restoration may be incomplete.", "Exit problem", MessageBoxButton.OK, MessageBoxImage.Warning);
                allowClose = true; await Dispatcher.InvokeAsync(Close);
            }
        }
    }
}
