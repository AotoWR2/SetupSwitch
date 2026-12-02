using System.ComponentModel;
using SetupSwitch.Core;
using SetupSwitch.Windows;

namespace SetupSwitch.Tests;

[Trait("Category", "Unit")]
public sealed class WindowsProcessTests
{
    [Fact]
    public async Task RemovedHighValueAndUnsupportedOriginalCannotCausePriorityWrites()
    {
        var access = new FakeProcessAccess();
        var handle = access.Add();
        var processes = new WindowsProcesses(access);
        Assert.False((await processes.SetPriorityAsync(handle.Target, (ProcessPriority)4, default)).MayHaveChanged);
        Assert.Equal(0, access.OpenCount);
        // Native reads report ERROR_NOT_SUPPORTED for High and Realtime baselines.
        handle.ReadFailure = new Win32Exception(50);
        var result = await processes.SetPriorityAsync(handle.Target, ProcessPriority.AboveNormal, default);
        Assert.False(result.MayHaveChanged);
        Assert.Null(result.PreviousPriority);
        Assert.DoesNotContain("write", handle.Calls);
    }

    [Fact]
    public async Task PriorityReadsBaselineAndWritesThroughOneVerifiedHandle()
    {
        var access = new FakeProcessAccess();
        var handle = access.Add();
        var result = await new WindowsProcesses(access).SetPriorityAsync(handle.Target, ProcessPriority.AboveNormal, default);
        Assert.Equal(ProcessPriority.BelowNormal, result.PreviousPriority);
        Assert.True(result.MayHaveChanged);
        Assert.Equal(OperationOutcome.Succeeded, result.Result.Outcome);
        Assert.Equal(["details", "read", "write", "dispose"], handle.Calls);
        Assert.Equal(1, access.OpenCount);
    }

    [Theory]
    [InlineData("pid")]
    [InlineData("creation")]
    [InlineData("path")]
    [InlineData("user")]
    [InlineData("session")]
    [InlineData("critical")]
    [InlineData("system")]
    [InlineData("self")]
    [InlineData("exited")]
    [InlineData("unreadable")]
    public async Task IneligibleOrChangedIdentityNeverWritesOrCloses(string change)
    {
        var access = new FakeProcessAccess();
        var handle = access.Add();
        var target = handle.Target;
        handle.Details = change switch
        {
            "pid" => handle.Details with { Identity = new(999, 123456) },
            "creation" => handle.Details with { Identity = new(123, 123457) },
            "path" => handle.Details with { ExecutablePath = @"C:\Other\sample.exe" },
            "user" => handle.Details with { UserSid = "other" },
            "session" => handle.Details with { SessionId = 2 },
            "critical" => handle.Details with { IsCritical = true },
            "system" => handle.Details with { IsSystemProcess = true },
            "self" => handle.Details with { Identity = new(100, 123456) },
            _ => handle.Details
        };
        handle.HasExited = change == "exited";
        if (change == "unreadable") handle.DetailFailure = new Win32Exception(5);
        var processes = new WindowsProcesses(access);
        var write = await processes.SetPriorityAsync(target, ProcessPriority.AboveNormal, default);
        var close = await processes.RequestCloseAsync(target, () => true, default);
        Assert.False(write.MayHaveChanged);
        Assert.Null(write.PreviousPriority);
        Assert.Equal(OperationOutcome.Warning, close.Outcome);
        Assert.DoesNotContain("write", handle.Calls);
        Assert.DoesNotContain("close", handle.Calls);
        Assert.Equal(2, handle.Calls.Count(c => c == "dispose"));
    }

    [Fact]
    public async Task UnreadablePriorityNeverWritesAndFailedWriteRetainsBaseline()
    {
        var access = new FakeProcessAccess();
        var handle = access.Add();
        var processes = new WindowsProcesses(access);
        handle.ReadFailure = new Win32Exception(5);
        var denied = await processes.SetPriorityAsync(handle.Target, ProcessPriority.AboveNormal, default);
        Assert.Null(denied.PreviousPriority);
        Assert.False(denied.MayHaveChanged);
        Assert.DoesNotContain("write", handle.Calls);
        handle.ReadFailure = null;
        handle.WriteFailure = new Win32Exception(5);
        var uncertain = await processes.SetPriorityAsync(handle.Target, ProcessPriority.AboveNormal, default);
        Assert.Equal(ProcessPriority.BelowNormal, uncertain.PreviousPriority);
        Assert.True(uncertain.MayHaveChanged);
        Assert.Equal(OperationOutcome.Warning, uncertain.Result.Outcome);
    }

    [Fact]
    public async Task InvalidPriorityAndAlreadyMatchingPriorityDoNotWrite()
    {
        var access = new FakeProcessAccess();
        var handle = access.Add();
        var processes = new WindowsProcesses(access);
        Assert.False((await processes.SetPriorityAsync(handle.Target, (ProcessPriority)99, default)).MayHaveChanged);
        Assert.Equal(0, access.OpenCount);
        var matching = await processes.SetPriorityAsync(handle.Target, ProcessPriority.BelowNormal, default);
        Assert.False(matching.MayHaveChanged);
        Assert.Equal(OperationOutcome.Skipped, matching.Result.Outcome);
        Assert.DoesNotContain("write", handle.Calls);
    }

    [Fact]
    public async Task ScanReportsDenialAndSkipsOtherSessionsSelfAndCriticalProcesses()
    {
        var access = new FakeProcessAccess();
        access.Add().DetailFailure = new Win32Exception(5);
        access.Add(124).Details = new(new(124, 123456), @"C:\Apps\sample.exe", "test-user", 2, false);
        var self = access.Add(100);
        var critical = access.Add(125);
        critical.Details = critical.Details with { IsCritical = true };
        var scan = await new WindowsProcesses(access).ScanAsync(default);
        Assert.False(scan.IsComplete);
        Assert.Single(scan.Issues);
        Assert.Empty(scan.Processes);
        Assert.Empty(self.Calls);
    }

    [Fact]
    public async Task StateDistinguishesReusedPidExitedAndAccessDenied()
    {
        var access = new FakeProcessAccess();
        var handle = access.Add();
        var target = handle.Target;
        var processes = new WindowsProcesses(access);
        handle.Details = handle.Details with { Identity = new(123, 987654) };
        Assert.Equal(ProcessState.IdentityMismatch, (await processes.GetStateAsync(target, default)).State);
        access.OpenFailure = new Win32Exception(5);
        Assert.Equal(ProcessState.Unavailable, (await processes.GetStateAsync(target, default)).State);
        access.OpenFailure = new ProcessGoneException();
        Assert.Equal(ProcessState.Exited, (await processes.GetStateAsync(target, default)).State);
    }

    [Fact]
    public async Task QueryInvalidParameterCannotBeMistakenForProcessExit()
    {
        var access = new FakeProcessAccess();
        var handle = access.Add();
        handle.DetailFailure = new Win32Exception(87);
        var processes = new WindowsProcesses(access);
        Assert.False((await processes.ScanAsync(default)).IsComplete);
        Assert.Equal(ProcessState.Unavailable, (await processes.GetStateAsync(handle.Target, default)).State);
    }

    [Fact]
    public async Task CancellationPreventsNativeOpen()
    {
        var access = new FakeProcessAccess();
        var handle = access.Add();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new WindowsProcesses(access).SetPriorityAsync(handle.Target, ProcessPriority.AboveNormal, cancellation.Token));
        Assert.Equal(0, access.OpenCount);
    }
}
