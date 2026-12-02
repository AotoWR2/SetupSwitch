using SetupSwitch.Core;
using SetupSwitch.Windows;

namespace SetupSwitch.Tests;

[Trait("Category", "Unit")]
public sealed class StartupRegistrationTests
{
    private const string Executable = @"C:\Program Files\SetupSwitch\SetupSwitch.App.exe";

    [Fact]
    public async Task QuotedRegistrationIsIdempotentAndCanBeDisabled()
    {
        var entry = new Entry();
        var registration = new WindowsStartupRegistration(Executable, entry, _ => true);
        Assert.False((await registration.ReadAsync(default)).IsRegistered);
        Assert.Equal(OperationOutcome.Succeeded, (await registration.SetEnabledAsync(true, default)).Outcome);
        Assert.Equal("\"" + Executable + "\" --startup", entry.Value);
        Assert.True((await registration.ReadAsync(default)).MatchesExecutable);
        Assert.Equal(OperationOutcome.Skipped, (await registration.SetEnabledAsync(true, default)).Outcome);
        Assert.Equal(1, entry.Writes);
        await registration.SetEnabledAsync(false, default);
        Assert.Null(entry.Value);
        Assert.Equal(2, entry.Writes);
    }

    [Fact]
    public async Task UnrecognizedValueCannotBeOverwrittenOrRemoved()
    {
        var entry = new Entry { Value = @"C:\Other\tool.exe --important" };
        var registration = new WindowsStartupRegistration(Executable, entry, _ => true);
        Assert.False((await registration.ReadAsync(default)).CanEnable);
        Assert.Equal(OperationOutcome.Warning, (await registration.SetEnabledAsync(true, default)).Outcome);
        Assert.Equal(OperationOutcome.Warning, (await registration.SetEnabledAsync(false, default)).Outcome);
        Assert.Equal(0, entry.Writes);
        Assert.Equal(@"C:\Other\tool.exe --important", entry.Value);
    }

    [Fact]
    public async Task MovedExecutableIsReportedAndCanBeRepairedOrDisabled()
    {
        var entry = new Entry { Value = WindowsStartupRegistration.CommandFor(@"C:\Old\SetupSwitch.App.exe") };
        var registration = new WindowsStartupRegistration(Executable, entry, _ => true);
        var state = await registration.ReadAsync(default);
        Assert.True(state.IsRegistered);
        Assert.False(state.MatchesExecutable);
        await registration.SetEnabledAsync(true, default);
        Assert.Equal(WindowsStartupRegistration.CommandFor(Executable), entry.Value);
        var missing = new WindowsStartupRegistration(Executable, entry, _ => false);
        Assert.False((await missing.ReadAsync(default)).CanEnable);
        Assert.Equal(OperationOutcome.Warning, (await missing.SetEnabledAsync(true, default)).Outcome);
        Assert.Equal(OperationOutcome.Succeeded, (await missing.SetEnabledAsync(false, default)).Outcome);
    }

    [Theory]
    [InlineData(@"C:\dotnet\dotnet.exe")]
    [InlineData(@"C:\Tools\SetupSwitch.App.exe --startup")]
    [InlineData("C:\\bad\"path\\SetupSwitch.App.exe")]
    public void UnsupportedExecutableCannotBecomeStartupCommand(string path)
        => Assert.Null(WindowsStartupRegistration.CommandFor(path));

    [Fact]
    public async Task DeniedAccessAndCancellationNeverReportSuccess()
    {
        var entry = new Entry { Denied = true };
        var registration = new WindowsStartupRegistration(Executable, entry, _ => true);
        Assert.False((await registration.ReadAsync(default)).CanEnable);
        Assert.Equal(OperationOutcome.Warning, (await registration.SetEnabledAsync(true, default)).Outcome);
        entry.Denied = false;
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => registration.SetEnabledAsync(true, cancellation.Token));
        Assert.Equal(0, entry.Writes);
        Assert.Null(WindowsStartupRegistration.CommandFor("C:\\" + new string('x', 240) + "\\SetupSwitch.App.exe"));
    }

    private sealed class Entry : IStartupEntry
    {
        public string? Value { get; set; }
        public int Writes { get; private set; }
        public bool Denied { get; set; }
        public string? Read() => Denied ? throw new UnauthorizedAccessException() : Value;
        public void Write(string? value) { if (Denied) throw new UnauthorizedAccessException(); Value = value; Writes++; }
    }
}
