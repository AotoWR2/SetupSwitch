using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace SetupSwitch.App.ViewModels;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Notify(name);
        return true;
    }
    protected void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}

public sealed class UiCommand(Func<Task> action, Func<bool>? allowed, Action<Exception> failed) : ICommand
{
    private bool running;
    public event EventHandler? CanExecuteChanged;
    public Task Execution { get; private set; } = Task.CompletedTask;
    public bool CanExecute(object? parameter) => !running && (allowed?.Invoke() ?? true);
    public void Execute(object? parameter)
    {
        if (!CanExecute(parameter)) return;
        Execution = ExecuteAsync();
        Refresh();
    }
    public async Task ExecuteAsync()
    {
        if (running || !(allowed?.Invoke() ?? true)) return;
        running = true;
        Refresh();
        try { await action(); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { failed(ex); }
        finally { running = false; Refresh(); }
    }
    public void Refresh() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
