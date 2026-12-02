using System.Collections.Concurrent;
using System.Collections.Immutable;
using SetupSwitch.Core;

namespace SetupSwitch.Tests;

internal sealed class ManualOperationClock : IOperationClock
{
    private readonly object sync = new();
    private readonly List<Waiter> waits = [];
    private TimeSpan elapsed;
    public TimeSpan Elapsed { get { lock (sync) return elapsed; } }
    public int Pending { get { lock (sync) return waits.Count(w => !w.Completion.Task.IsCompleted); } }
    public Task DelayAsync(TimeSpan delay, CancellationToken token)
    {
        lock (sync)
        {
            token.ThrowIfCancellationRequested();
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var waiter = new Waiter(elapsed + delay, completion);
            waits.Add(waiter);
            return AwaitAsync(completion, token);
        }
    }
    private static async Task AwaitAsync(TaskCompletionSource completion, CancellationToken token)
    {
        using var registration = token.Register(() => completion.TrySetCanceled(token));
        await completion.Task.ConfigureAwait(false);
    }
    public void Advance(TimeSpan amount)
    {
        lock (sync)
        {
            elapsed += amount;
            foreach (var waiter in waits.Where(w => w.Due <= elapsed)) waiter.Completion.TrySetResult();
            waits.RemoveAll(w => w.Completion.Task.IsCompleted);
        }
    }
    private sealed record Waiter(TimeSpan Due, TaskCompletionSource Completion);
}

internal sealed class CoordinatorRig
{
    public ManualOperationClock Clock { get; } = new();
    public ConcurrentQueue<string> Calls { get; } = new();
    public FakeCoordinatorPower Power { get; }
    public FakeCoordinatorProcesses Processes { get; }
    public FakeCoordinatorLauncher Launcher { get; }
    public ProfileCoordinator Coordinator { get; }
    public CoordinatorRig()
    {
        Power = new(Calls);
        Processes = new(Calls);
        Launcher = new(Calls);
        Coordinator = new(Power, Processes, Launcher, Clock);
    }
    public static Profile Profile(string name = "Test", Guid? plan = null, ProcessPriority? priority = ProcessPriority.AboveNormal,
        ActivationAction action = ActivationAction.None) => Core.Profile.Create(name) with
    {
        PowerPlanId = plan,
        Rules = [new(@"C:\Apps\sample.exe", action, Priority: priority)]
    };
    public static async Task UntilAsync(Func<bool> condition)
    {
        // A wall-clock watchdog diagnoses a deadlock, never supplies timeout semantics to the test.
        using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition()) { watchdog.Token.ThrowIfCancellationRequested(); await Task.Yield(); }
    }
}

internal sealed class FakeCoordinatorPower(ConcurrentQueue<string> calls) : IPowerPlans
{
    public Guid Current { get; set; } = Guid.NewGuid();
    public bool CaptureFails { get; set; }
    public HashSet<Guid> Unavailable { get; } = [];
    public Func<Guid, CancellationToken, Task>? BeforeWrite { get; set; }
    public int Captures { get; private set; }
    public List<Guid> Writes { get; } = [];
    public Task<PowerPlanReadResult> ReadActiveAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Captures++;
        calls.Enqueue("power:read");
        return Task.FromResult(new PowerPlanReadResult(CaptureFails ? null : Current,
            new(CaptureFails ? OperationOutcome.Warning : OperationOutcome.Succeeded, "Read power", "Plan", "Capture")));
    }
    public async Task<OperationResult> SetActiveAsync(Guid id, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (BeforeWrite is not null) await BeforeWrite(id, token);
        calls.Enqueue("power:" + id);
        Writes.Add(id);
        if (Unavailable.Contains(id)) return new(OperationOutcome.Warning, "Set power", "Plan", "Unavailable");
        Current = id;
        return new(OperationOutcome.Succeeded, "Set power", "Plan", "Selected");
    }
}

internal sealed class FakeCoordinatorProcesses(ConcurrentQueue<string> calls) : IProcesses
{
    public ConcurrentDictionary<ProcessIdentity, ProcessPriority> Priorities { get; } = new();
    public ConcurrentDictionary<ProcessIdentity, byte> Denied { get; } = new();
    public Func<ProcessTarget, ProcessPriority, CancellationToken, Task>? BeforeWrite { get; set; }
    public Func<CancellationToken, Task>? BeforeScan { get; set; }
    public Func<ProcessTarget, ProcessPriority, bool>? FailWrite { get; set; }
    public bool UncertainFailure { get; set; }
    public bool ScanIncomplete { get; set; }
    public bool CloseExits { get; set; } = true;
    private int scans;
    public int Scans => Volatile.Read(ref scans);
    public ConcurrentQueue<(ProcessIdentity Identity, ProcessPriority Priority)> Writes { get; } = new();
    public ProcessIdentity Add(int pid = 123, long creation = 100, ProcessPriority priority = ProcessPriority.BelowNormal)
    {
        var id = new ProcessIdentity(pid, creation);
        Priorities[id] = priority;
        return id;
    }
    public async Task<ProcessScan> ScanAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Interlocked.Increment(ref scans);
        calls.Enqueue("scan");
        if (BeforeScan is not null) await BeforeScan(token);
        return new(Priorities.Keys.Select(id => new ProcessTarget(id, @"C:\Apps\sample.exe")).ToImmutableArray(),
            !ScanIncomplete, ScanIncomplete ? [new(OperationOutcome.Warning, "Scan", "Processes", "Denied")] : []);
    }
    public Task<PriorityReadResult> ReadPriorityAsync(ProcessTarget target, CancellationToken token) =>
        Task.FromResult(new PriorityReadResult(Priorities.GetValueOrDefault(target.Identity), new(OperationOutcome.Succeeded, "Read", "Process", "Read")));
    public async Task<PriorityChangeResult> SetPriorityAsync(ProcessTarget target, ProcessPriority value, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (BeforeWrite is not null) await BeforeWrite(target, value, token);
        calls.Enqueue("priority:" + value);
        if (!Priorities.TryGetValue(target.Identity, out var previous) || Denied.ContainsKey(target.Identity))
            return new(null, false, new(OperationOutcome.Warning, "Priority", target.ExecutablePath, "Unavailable"));
        Writes.Enqueue((target.Identity, value));
        if (FailWrite?.Invoke(target, value) == true)
        {
            if (UncertainFailure) Priorities[target.Identity] = value;
            return new(previous, UncertainFailure, new(OperationOutcome.Warning, "Priority", target.ExecutablePath, "Write failed"));
        }
        Priorities[target.Identity] = value;
        return new(previous, previous != value, new(previous == value ? OperationOutcome.Skipped : OperationOutcome.Succeeded, "Priority", target.ExecutablePath, "Applied"));
    }
    public Task<OperationResult> RequestCloseAsync(ProcessTarget target, Func<bool> allowed, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!allowed()) return Task.FromResult(new OperationResult(OperationOutcome.Skipped, "Close", target.ExecutablePath, "Disabled"));
        calls.Enqueue("close");
        if (CloseExits) Priorities.TryRemove(target.Identity, out _);
        return Task.FromResult(new OperationResult(OperationOutcome.Succeeded, "Close", target.ExecutablePath, "Requested"));
    }
    public Task<ProcessStateResult> GetStateAsync(ProcessTarget target, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var state = Denied.ContainsKey(target.Identity) ? ProcessState.Unavailable :
            Priorities.ContainsKey(target.Identity) ? ProcessState.Running :
            Priorities.Keys.Any(id => id.Pid == target.Identity.Pid) ? ProcessState.IdentityMismatch : ProcessState.Exited;
        calls.Enqueue("state");
        return Task.FromResult(new ProcessStateResult(state, new(state == ProcessState.Unavailable ? OperationOutcome.Warning : OperationOutcome.Succeeded, "State", target.ExecutablePath, state.ToString())));
    }
}

internal sealed class FakeCoordinatorLauncher(ConcurrentQueue<string> calls) : IApplicationLauncher
{
    public Func<CancellationToken, Task>? BeforeLaunch { get; set; }
    public OperationOutcome Outcome { get; set; } = OperationOutcome.Succeeded;
    public async Task<OperationResult> LaunchAsync(ApplicationRule rule, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (BeforeLaunch is not null) await BeforeLaunch(token);
        calls.Enqueue("launch");
        return new(Outcome, "Launch", rule.ExecutablePath, "Launch result");
    }
}
