using System.Diagnostics;
using System.Text.Json;

namespace SetupSwitch.Tests;

[Trait("Category", "WindowsIntegration")]
public sealed class DesktopLifecycleTests
{
    [WindowsIntegrationFact]
    public async Task ExplicitWindowExitAfterCompletedCleanupClosesWithoutASecondClosingEventFailure()
        => await RunHelperAsync("performance");

    [WindowsIntegrationFact]
    public async Task ApplicationRowsAllowEditingPriorityActionAndRemovingAnAccidentalRule()
        => await RunHelperAsync("editor-check");

    private static async Task RunHelperAsync(string mode)
    {
        var root = Path.Combine(Path.GetTempPath(), "SetupSwitch.ExitTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "SetupSwitch.Tests.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true
        };
        start.Environment["SETUPSWITCH_PERFORMANCE_TESTS"] = "1";
        foreach (var argument in new[] { "--setupswitch-test-helper", root, mode })
            start.ArgumentList.Add(argument);
        using var helper = Process.Start(start)!;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (!File.Exists(Path.Combine(root, "ready.json")))
            {
                Assert.False(helper.HasExited, "Desktop helper exited before it became ready.");
                await Task.Delay(50, timeout.Token);
            }
            // The helper first completes model cleanup, then requests normal window Exit.
            // This exercises the synchronous-await path that previously reentered Closing.
            await File.WriteAllTextAsync(Path.Combine(root, "stop"), "");
            await helper.WaitForExitAsync(timeout.Token);
            Assert.Equal(0, helper.ExitCode);
            Assert.True(File.Exists(Path.Combine(root, "closed.json")));
            using var result = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(root, "finished.json")));
            Assert.Equal(0, result.RootElement.GetProperty("MutationAttempts").GetInt32());
            Assert.False(result.RootElement.GetProperty("CleanupIncomplete").GetBoolean());
        }
        finally
        {
            await File.WriteAllTextAsync(Path.Combine(root, "stop"), "");
            await helper.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            Directory.Delete(root, true);
        }
    }
}
