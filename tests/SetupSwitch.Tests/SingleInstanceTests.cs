using System.Diagnostics;
using SetupSwitch.Windows;

namespace SetupSwitch.Tests;

[Trait("Category", "WindowsIntegration")]
public sealed class SingleInstanceTests
{
    [WindowsIntegrationFact]
    public void SeparateProcessStartupStaysQuietAndInteractiveLaunchSignalsPrimary()
    {
        var name = "SetupSwitch.Tests." + Guid.NewGuid().ToString("N");
        var root = Path.Combine(Path.GetTempPath(), name);
        Directory.CreateDirectory(root);
        try
        {
            // Stay on the owning thread until disposal; Windows mutex ownership is thread-bound.
            using var primary = new SingleInstance(name);
            Assert.True(primary.IsPrimary);
            using var signal = EventWaitHandle.OpenExisting(name + ".Open",
                new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = true });
            foreach (var mode in new[] { "startup", "interactive" })
            {
                var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "SetupSwitch.Tests.exe"))
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = root
                };
                foreach (var argument in new[] { "--setupswitch-test-helper", root, "instance-probe", name, mode })
                    start.ArgumentList.Add(argument);
                using var process = Process.Start(start)!;
                try
                {
                    Assert.True(process.WaitForExit(10000), "Instance probe did not exit.");
                    Assert.Equal(0, process.ExitCode);
                    Assert.Equal("secondary", File.ReadAllText(Path.Combine(root, "instance-result")));
                    Assert.Equal(mode == "interactive", signal.WaitOne(0));
                }
                finally
                {
                    // This probe performs no waits and exits itself; never terminate it for cleanup.
                    if (!process.HasExited) process.WaitForExit(10000);
                }
                File.Delete(Path.Combine(root, "instance-result"));
            }
        }
        finally
        {
            try { Directory.Delete(root, true); }
            catch (IOException) { } // Preserve diagnostics if an interrupted helper still holds a file.
        }
    }

    [WindowsIntegrationFact]
    public void SecondarySignalsOnlyInteractiveLaunchAndPrimaryCanBeReplacedAfterExit()
    {
        var name = "SetupSwitch.Tests." + Guid.NewGuid().ToString("N");
        using var received = new ManualResetEventSlim();
        using (var primary = new SingleInstance(name))
        {
            Assert.True(primary.IsPrimary);
            // Separate thread avoids the recursive ownership semantics of a Windows mutex.
            Exception? failure = null;
            var secondary = new Thread(() =>
            {
                try
                {
                    using var other = new SingleInstance(name);
                    Assert.False(other.IsPrimary);
                    other.NotifyExisting(startupLaunch: true);
                    // Inspect the test-owned event directly: startup must not signal it.
                    using var signal = EventWaitHandle.OpenExisting(name + ".Open",
                        new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = true });
                    Assert.False(signal.WaitOne(0));
                    other.NotifyExisting(startupLaunch: false);
                }
                catch (Exception ex) { failure = ex; }
            });
            secondary.Start();
            Assert.True(secondary.Join(TimeSpan.FromSeconds(5)));
            Assert.Null(failure);
            // Signal must survive until the first window has initialized and starts listening.
            primary.Listen(() => received.Set());
            Assert.True(received.Wait(TimeSpan.FromSeconds(5)));
        }
        using var replacement = new SingleInstance(name);
        Assert.True(replacement.IsPrimary);
    }
}
