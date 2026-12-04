using System.Collections.Immutable;
using SetupSwitch.Core;

namespace SetupSwitch.Tests;

[Trait("Category", "Unit")]
public sealed class DisplayHistoryTests : IDisposable
{
    [Theory]
    [InlineData("{\"version\":2,\"displays\":[]}")]
    [InlineData("{\"version\":1,\"version\":1,\"displays\":[]}")]
    [InlineData("{\"version\":1,\"displays\":null}")]
    [InlineData("{\"version\":1,\"displays\":[null]}")]
    [InlineData("{\"version\":1,\"displays\":[],\"profileId\":\"unexpected\"}")]
    public async Task InvalidHistoryIsPreservedAndDoesNotBlockCurrentDiscovery(string json)
    {
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(FilePath, json);
        var result = await new DisplayHistoryStore(FilePath).RememberAsync([Display("current")]);
        Assert.NotNull(result.Error);
        Assert.Equal(Display("current"), Assert.Single(result.Displays));
        Assert.Equal(json, await File.ReadAllTextAsync(FilePath));
        Assert.False(File.Exists(FilePath + ".bak"));
    }

    private readonly string root = Path.Combine(Path.GetTempPath(), "SetupSwitch.DisplayHistoryTests", Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(root, "display-history.json");
    private static ConnectedDisplay Display(string id) => new(@"\\?\DISPLAY#" + id, "Display " + id);

    [Fact]
    public async Task ObservationsAccumulateAcrossDisconnectsAndRestartWithoutRewritingUnchangedHistory()
    {
        var store = new DisplayHistoryStore(FilePath);
        Assert.Null((await store.RememberAsync([Display("A"), Display("B")])).Error);
        await store.RememberAsync([Display("A"), Display("B"), Display("C")]);
        var bytes = await File.ReadAllBytesAsync(FilePath);
        var writeTime = File.GetLastWriteTimeUtc(FilePath);
        var result = await store.RememberAsync([Display("A"), Display("C")]);
        Assert.Equal(3, result.Displays.Length);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(FilePath));
        Assert.Equal(writeTime, File.GetLastWriteTimeUtc(FilePath));
        var restarted = new DisplayHistoryStore(FilePath);
        Assert.Equal(3, (await restarted.RememberAsync(default)).Displays.Length);
        Assert.Equal(3, (await restarted.RememberAsync([Display("B")])).Displays.Length);
    }

    [Fact]
    public async Task FailedCommitAndCorruptHistoryPreserveExistingBytes()
    {
        await new DisplayHistoryStore(FilePath).RememberAsync([Display("A")]);
        var valid = await File.ReadAllBytesAsync(FilePath);
        var failing = new DisplayHistoryStore(FilePath, new FailingCommit());
        Assert.NotNull((await failing.RememberAsync([Display("B")])).Error);
        Assert.Equal(valid, await File.ReadAllBytesAsync(FilePath));
        Assert.Empty(Directory.GetFiles(root, "*.tmp"));
        await File.WriteAllTextAsync(FilePath, "broken");
        Assert.NotNull((await new DisplayHistoryStore(FilePath).RememberAsync([Display("C")])).Error);
        Assert.Equal("broken", await File.ReadAllTextAsync(FilePath));
    }

    [Fact]
    public async Task FailedWriteRetriesDisconnectedDevicesWithoutLosingPreviousHistory()
    {
        await new DisplayHistoryStore(FilePath).RememberAsync([Display("A")]);
        var original = await File.ReadAllBytesAsync(FilePath);
        var commit = new RetryCommit();
        var store = new DisplayHistoryStore(FilePath, commit);
        Assert.NotNull((await store.RememberAsync([Display("B")])).Error);
        Assert.Equal(original, await File.ReadAllBytesAsync(FilePath));
        Assert.Equal(2, (await store.RememberAsync([])).Displays.Length);
        Assert.Equal(original, await File.ReadAllBytesAsync(FilePath));
        commit.Fail = false;
        Assert.Null((await store.RememberAsync([])).Error);
        var restarted = await new DisplayHistoryStore(FilePath).RememberAsync(default);
        Assert.Equal(new[] { Display("A"), Display("B") }, restarted.Displays);
        Assert.Equal(original, await File.ReadAllBytesAsync(FilePath + ".bak"));
        var attempts = commit.Attempts;
        await store.RememberAsync([]);
        Assert.Equal(attempts, commit.Attempts); // Successful persistence ends retries.
        Assert.Empty(Directory.GetFiles(root, "*.tmp"));
    }

    [Fact]
    public async Task CorruptHistoryRetainsSessionObservationsAcrossDisconnectWithoutOverwritingFile()
    {
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(FilePath, "broken");
        var store = new DisplayHistoryStore(FilePath);
        await store.RememberAsync([Display("A")]);
        await store.RememberAsync([]);
        var result = await store.RememberAsync([Display("B")]);
        Assert.NotNull(result.Error);
        Assert.Equal(new[] { Display("A"), Display("B") }, result.Displays);
        Assert.Equal("broken", await File.ReadAllTextAsync(FilePath));
        Assert.False(File.Exists(FilePath + ".bak"));
        Assert.Empty(Directory.GetFiles(root, "*.tmp"));
    }

    [Fact]
    public async Task DuplicateIdentitiesAndOverflowAreRejectedWithoutEviction()
    {
        var store = new DisplayHistoryStore(FilePath);
        Assert.NotNull((await store.RememberAsync([Display("A"), Display("a")])).Error);
        Assert.False(File.Exists(FilePath));
        var full = Enumerable.Range(0, DisplayHistoryStore.MaximumDisplays).Select(i => Display(i.ToString())).ToImmutableArray();
        Assert.Null((await store.RememberAsync(full)).Error);
        var result = await store.RememberAsync([Display("extra")]);
        Assert.NotNull(result.Error);
        Assert.Equal(DisplayHistoryStore.MaximumDisplays, result.Displays.Length);
    }

    private sealed class FailingCommit : IAtomicFileCommit
    { public void Commit(string temporaryPath, string destinationPath, string backupPath) => throw new IOException("Fixture failure"); }
    private sealed class RetryCommit : IAtomicFileCommit
    {
        public bool Fail { get; set; } = true;
        public int Attempts { get; private set; }
        public void Commit(string temporaryPath, string destinationPath, string backupPath)
        {
            Attempts++;
            if (Fail) throw new IOException("Fixture failure");
            new AtomicFileCommit().Commit(temporaryPath, destinationPath, backupPath);
        }
    }
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
}
