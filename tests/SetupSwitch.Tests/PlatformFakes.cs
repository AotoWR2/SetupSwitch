using SetupSwitch.Core;
using SetupSwitch.Windows;

namespace SetupSwitch.Tests;

internal sealed class FakeProcessAccess : IProcessAccess
{
    public int CurrentPid => 100;
    public int CurrentSessionId => 1;
    public string CurrentUserSid => "test-user";
    public Dictionary<int, FakeProcessHandle> Handles { get; } = [];
    public Exception? OpenFailure { get; set; }
    public int OpenCount { get; private set; }
    public IReadOnlyList<int> EnumerateProcessIds() => Handles.Keys.ToArray();
    public int ReadSessionId(int pid) => Handles[pid].Details.SessionId;
    public IProcessHandle Open(int pid, bool forPriorityWrite)
    {
        OpenCount++;
        if (OpenFailure is { } failure) throw failure;
        if (!Handles.TryGetValue(pid, out var handle)) throw new ProcessGoneException();
        return handle;
    }

    public FakeProcessHandle Add(int pid = 123, string path = @"C:\Apps\sample.exe")
    {
        var handle = new FakeProcessHandle { Details = new(new(pid, 123456), path, CurrentUserSid, CurrentSessionId, false) };
        Handles.Add(pid, handle);
        return handle;
    }
}

internal sealed class FakeProcessHandle : IProcessHandle
{
    public required ProcessDetails Details { get; set; }
    public ProcessPriority Priority { get; set; } = ProcessPriority.BelowNormal;
    public bool HasExited { get; set; }
    public bool AcceptClose { get; set; } = true;
    public Exception? ReadFailure { get; set; }
    public Exception? DetailFailure { get; set; }
    public Exception? WriteFailure { get; set; }
    public Action? OnClose { get; set; }
    public List<string> Calls { get; } = [];
    public ProcessTarget Target => new(Details.Identity, Details.ExecutablePath);
    public ProcessDetails ReadDetails()
    {
        Calls.Add("details");
        if (DetailFailure is { } failure) throw failure;
        return Details;
    }
    public ProcessPriority ReadPriority()
    {
        Calls.Add("read");
        if (ReadFailure is { } failure) throw failure;
        return Priority;
    }
    public void SetPriority(ProcessPriority priority)
    {
        Calls.Add("write");
        if (WriteFailure is { } failure) throw failure;
        Priority = priority;
    }
    public bool RequestMainWindowClose()
    {
        Calls.Add("close");
        OnClose?.Invoke();
        return AcceptClose;
    }
    public void Dispose() => Calls.Add("dispose");
}

internal sealed class FakeLaunchAccess : IExecutableLaunchAccess
{
    public bool Exists { get; set; } = true;
    public List<(string Path, string Arguments, string Directory)> Starts { get; } = [];
    public bool FileExists(string path) => Exists;
    public bool DirectoryExists(string path) => Exists;
    public void Start(string executablePath, string arguments, string workingDirectory) => Starts.Add((executablePath, arguments, workingDirectory));
}

internal sealed class FakeOperationClock : IOperationClock
{
    public TimeSpan Elapsed { get; private set; }
    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Elapsed += delay;
        return Task.CompletedTask;
    }
}
