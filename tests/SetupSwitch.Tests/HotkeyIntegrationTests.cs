using SetupSwitch.Core;
using SetupSwitch.Windows;

namespace SetupSwitch.Tests;

public sealed class HotkeyIntegrationFactAttribute : FactAttribute
{
    public HotkeyIntegrationFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("SETUPSWITCH_HOTKEY_TESTS") != "1")
            Skip = "Real global registration requires SETUPSWITCH_HOTKEY_TESTS=1 and tests/hotkeys.runsettings.";
    }
}

[Trait("Category", "OSChanging")]
[Trait("Feature", "Hotkeys")]
public sealed class HotkeyIntegrationTests
{
    [HotkeyIntegrationFact]
    public void NativeRegistrationDetectsConflictAndReleasesCombination()
    {
        // Test-owned message window; no keystrokes, profile activation or unrelated registrations.
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var window = new TestWindow();
                var native = new WindowsHotkeyRegistration(window.Handle);
                try
                {
                    var registered = native.Register(1, "Ctrl+Alt+Shift+F24");
                    Assert.Equal(OperationOutcome.Succeeded, registered.Outcome);
                    Assert.NotEqual(OperationOutcome.Succeeded, native.Register(2, "Ctrl+Alt+Shift+F24").Outcome);
                    Assert.Equal(OperationOutcome.Succeeded, native.Unregister(1).Outcome);
                    Assert.Equal(OperationOutcome.Succeeded, native.Register(2, "Ctrl+Alt+Shift+F24").Outcome);
                }
                finally { native.Unregister(1); native.Unregister(2); }
            }
            catch (Exception ex) { failure = ex; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)));
        Assert.Null(failure);
    }

    private sealed class TestWindow : System.Windows.Forms.NativeWindow, IDisposable
    {
        public TestWindow() => CreateHandle(new System.Windows.Forms.CreateParams { Parent = new nint(-3) });
        public void Dispose() => DestroyHandle();
    }
}
