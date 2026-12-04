using System.ComponentModel;
using SetupSwitch.Core;
using SetupSwitch.Windows;

namespace SetupSwitch.Tests;

[Trait("Category", "Unit")]
public sealed class ApplicationActionTests
{
    [Fact]
    public async Task WindowsComponentsCannotBeLaunchedThroughProfileRules()
    {
        var access = new FakeLaunchAccess();
        var result = await new WindowsApplicationLauncher(new WindowsProcesses(new FakeProcessAccess()), access)
            .LaunchAsync(new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe"), ActivationAction.Launch), default);
        Assert.Equal(OperationOutcome.Warning, result.Outcome);
        Assert.Empty(access.Starts);
    }

    [Fact]
    public async Task LaunchUsesExactPathAndLiteralArguments()
    {
        var processes = new FakeProcessAccess();
        processes.Add(path: @"C:\Other\sample.exe");
        var launch = new FakeLaunchAccess();
        var args = "\"hello world\" & %PATH% | $(not-a-shell)";
        var result = await new WindowsApplicationLauncher(new WindowsProcesses(processes), launch)
            .LaunchAsync(new(@"C:\Apps\sample.exe", ActivationAction.Launch, args), default);
        Assert.Equal(OperationOutcome.Succeeded, result.Outcome);
        Assert.Equal((@"C:\Apps\sample.exe", args, @"C:\Apps"), Assert.Single(launch.Starts));
        Assert.DoesNotContain(args, result.Reason);
    }

    [Theory]
    [InlineData("matching")]
    [InlineData("denied")]
    [InlineData("missing")]
    [InlineData("not-launch")]
    [InlineData("invalid")]
    public async Task UnsafeOrUnnecessaryLaunchIsSkipped(string reason)
    {
        var processes = new FakeProcessAccess();
        if (reason == "matching") processes.Add();
        if (reason == "denied") processes.Add().DetailFailure = new Win32Exception(5);
        var launch = new FakeLaunchAccess { Exists = reason != "missing" };
        var rule = new ApplicationRule(reason == "invalid" ? "sample.exe" : @"C:\Apps\sample.exe",
            reason == "not-launch" ? ActivationAction.None : ActivationAction.Launch);
        var result = await new WindowsApplicationLauncher(new WindowsProcesses(processes), launch).LaunchAsync(rule, default);
        Assert.NotEqual(OperationOutcome.Succeeded, result.Outcome);
        Assert.Empty(launch.Starts);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task EitherClosingVetoPreventsEveryRequest(bool profileAllows, bool globalVeto)
    {
        var access = new FakeProcessAccess();
        var handle = access.Add();
        var stage = new GracefulCloseStage(new WindowsProcesses(access), new FakeOperationClock());
        await stage.ExecuteAsync([handle.Target.ExecutablePath], profileAllows, () => globalVeto, default);
        Assert.DoesNotContain("close", handle.Calls);
        Assert.Equal(0, access.OpenCount);
    }

    [Fact]
    public async Task MultipleRefusingProcessesShareOneDeadlineAndOnlyOneRequestEach()
    {
        var access = new FakeProcessAccess();
        var first = access.Add();
        var second = access.Add(124);
        var other = access.Add(125, @"C:\Other\sample.exe");
        var clock = new FakeOperationClock();
        var results = await new GracefulCloseStage(new WindowsProcesses(access), clock)
            .ExecuteAsync([first.Target.ExecutablePath, first.Target.ExecutablePath], true, () => false, default);
        Assert.Equal(TimeSpan.FromSeconds(5), clock.Elapsed);
        Assert.Equal(1, first.Calls.Count(c => c == "close"));
        Assert.Equal(1, second.Calls.Count(c => c == "close"));
        Assert.DoesNotContain("close", other.Calls);
        var result = Assert.Single(results);
        Assert.Contains("2 matching processes", result.Reason);
        Assert.Contains("still running", result.Reason);
    }

    [Fact]
    public async Task MultiProcessCloseGroupsIdenticalWarningsAndKeepsConfirmedExitSeparate()
    {
        var access = new FakeProcessAccess();
        var first = access.Add();
        first.OnClose = () => first.HasExited = true;
        var second = access.Add(124);
        var third = access.Add(125);
        second.AcceptClose = third.AcceptClose = false;
        var results = await new GracefulCloseStage(new WindowsProcesses(access), new FakeOperationClock())
            .ExecuteAsync([first.Target.ExecutablePath], true, () => false, default);
        Assert.Equal(2, results.Length);
        Assert.Contains(results, r => r.Outcome == OperationOutcome.Succeeded && r.Reason == "Original process exited.");
        Assert.Contains(results, r => r.Outcome == OperationOutcome.Warning && r.Reason.StartsWith("2 matching processes:"));
        foreach (var handle in new[] { first, second, third })
            Assert.Equal(1, handle.Calls.Count(c => c == "close"));
    }

    [Fact]
    public async Task GlobalVetoEnabledDuringStagePreventsRemainingRequests()
    {
        var access = new FakeProcessAccess();
        var first = access.Add();
        var second = access.Add(124);
        var veto = false;
        first.OnClose = () => { veto = true; first.HasExited = true; };
        var results = await new GracefulCloseStage(new WindowsProcesses(access), new FakeOperationClock())
            .ExecuteAsync([first.Target.ExecutablePath], true, () => veto, default);
        Assert.DoesNotContain("close", second.Calls);
        Assert.Contains(results, r => r.Reason == "Original process exited.");
    }

    [Fact]
    public async Task NoWindowIsReportedWithoutWaitingOrRetrying()
    {
        var access = new FakeProcessAccess();
        var handle = access.Add();
        handle.AcceptClose = false;
        var clock = new FakeOperationClock();
        var results = await new GracefulCloseStage(new WindowsProcesses(access), clock)
            .ExecuteAsync([handle.Target.ExecutablePath], true, () => false, default);
        Assert.Equal(TimeSpan.Zero, clock.Elapsed);
        Assert.Single(results);
        Assert.Equal(OperationOutcome.Warning, results[0].Outcome);
        Assert.Equal(1, handle.Calls.Count(c => c == "close"));
    }
}
