using SetupSwitch.Core;
using SetupSwitch.Windows;

namespace SetupSwitch.Tests;

internal sealed class FakeHotkeyRegistration : IHotkeyRegistration
{
    public Dictionary<int, string> Registered { get; } = [];
    public HashSet<string> Conflicts { get; } = [];
    public bool FailRelease { get; set; }
    public OperationResult Register(int id, string hotkey)
    {
        if (Conflicts.Contains(hotkey) || Registered.Values.Contains(hotkey))
            return new(OperationOutcome.Warning, "Register", hotkey, "Shortcut conflict.");
        Registered.Add(id, hotkey);
        return new(OperationOutcome.Succeeded, "Register", hotkey, "Registered");
    }
    public OperationResult Unregister(int id)
    {
        if (FailRelease) return new(OperationOutcome.Warning, "Unregister", "Shortcut", "Fixture failure");
        Registered.Remove(id);
        return new(OperationOutcome.Succeeded, "Unregister", "Shortcut", "Released");
    }
}

[Trait("Category", "Unit")]
public sealed class HotkeyTests
{
    [Fact]
    public void ConflictAndAbandonedEditKeepOriginalBindingAndCommitRetiresOldMessages()
    {
        var native = new FakeHotkeyRegistration();
        using var bindings = new HotkeyBindings(native);
        var id = Guid.NewGuid();
        using (var first = bindings.Prepare(id, "Ctrl+Alt+A", out _)) first!.Commit();
        var oldId = Assert.Single(native.Registered).Key;
        native.Conflicts.Add("ALT+CTRL+B");
        Assert.Null(bindings.Prepare(id, "Ctrl+Alt+B", out var error));
        Assert.Contains("conflict", error!);
        Assert.Equal(id, bindings.Resolve(oldId));
        using (var cancelled = bindings.Prepare(id, "Ctrl+Alt+C", out _))
        {
            Assert.Equal(2, native.Registered.Count);
            Assert.Null(bindings.Resolve(native.Registered.Keys.Max()));
        }
        Assert.Single(native.Registered);
        using (var change = bindings.Prepare(id, "Ctrl+Alt+D", out _)) change!.Commit();
        Assert.Null(bindings.Resolve(oldId));
        Assert.Equal(id, bindings.Resolve(Assert.Single(native.Registered).Key));
    }

    [Fact]
    public void InitialConflictDoesNotDisableOtherProfilesAndDeletionReleasesOnlyItsBinding()
    {
        var native = new FakeHotkeyRegistration();
        using var bindings = new HotkeyBindings(native);
        var a = Profile.Create("Unavailable") with { Hotkey = "Ctrl+Alt+A" };
        var b = Profile.Create("Available") with { Hotkey = "Ctrl+Alt+B" };
        native.Conflicts.Add("ALT+CTRL+A");
        bindings.Load([a, b]);
        Assert.Contains("Unavailable", bindings.Status);
        var nativeId = Assert.Single(native.Registered).Key;
        Assert.Equal(b.Id, bindings.Resolve(nativeId));
        bindings.Remove(a.Id);
        Assert.Single(native.Registered);
        bindings.Remove(b.Id);
        Assert.Empty(native.Registered);
        Assert.Null(bindings.Resolve(nativeId));
    }

    [Fact]
    public void FailedReleaseDisablesDispatchAndIsRetriedOnDispose()
    {
        var native = new FakeHotkeyRegistration();
        var bindings = new HotkeyBindings(native);
        var profile = Profile.Create("Test") with { Hotkey = "Ctrl+Alt+A" };
        bindings.Load([profile]);
        var nativeId = Assert.Single(native.Registered).Key;
        native.FailRelease = true;
        bindings.Remove(profile.Id);
        Assert.Null(bindings.Resolve(nativeId));
        Assert.Contains("could not be released", bindings.Status);
        native.FailRelease = false;
        bindings.Dispose();
        Assert.Empty(native.Registered);
    }

    [Theory]
    [InlineData("Ctrl+Alt+A", 0x4003u, 0x41u)]
    [InlineData("Shift+F24", 0x4004u, 0x87u)]
    [InlineData("Ctrl+0", 0x4002u, 0x30u)]
    public void NativeMappingAlwaysRequestsNoRepeat(string shortcut, uint modifiers, uint key)
        => Assert.Equal((modifiers, key), WindowsHotkeyRegistration.Parse(shortcut)!.Value);

    [Theory]
    [InlineData("Ctrl+F12")]
    [InlineData("Alt+F4")]
    [InlineData("Win+A")]
    [InlineData("A")]
    public void ReservedOrBareKeysCannotReachRegistration(string shortcut)
        => Assert.Null(WindowsHotkeyRegistration.Parse(shortcut));
}
