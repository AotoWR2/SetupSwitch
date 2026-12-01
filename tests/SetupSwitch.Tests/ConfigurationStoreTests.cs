using SetupSwitch.Core;

namespace SetupSwitch.Tests;

[Trait("Category", "Unit")]
public sealed class ConfigurationStoreTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "SetupSwitch.Tests", Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(directory, "configuration.json");
    private static Configuration Library(string name) => Configuration.Empty with { Profiles = [Profile.Create(name)] };

    [Fact]
    public async Task CrudPersistsAcrossStoreInstancesWithPreviousValidBackup()
    {
        var store = new ConfigurationStore(FilePath);
        Assert.Equal(ConfigurationLoadStatus.Missing, (await store.LoadAsync()).Status);
        var initial = Library("First");
        Assert.True((await store.SaveAsync(initial)).Saved);
        var updated = ProfileLibrary.Duplicate(initial, initial.Profiles[0].Id, "Second").Configuration;
        Assert.True((await store.SaveAsync(updated)).Saved);
        var loaded = await new ConfigurationStore(FilePath).LoadAsync();
        Assert.Equal(ConfigurationLoadStatus.Loaded, loaded.Status);
        Assert.Equal(ConfigurationJson.Serialize(updated), ConfigurationJson.Serialize(loaded.Configuration!));
        Assert.Equal(ConfigurationJson.Serialize(initial), await File.ReadAllBytesAsync(FilePath + ".bak"));
        var deleted = ProfileLibrary.Delete(updated, initial.Profiles[0].Id).Configuration;
        Assert.True((await store.SaveAsync(deleted)).Saved);
        Assert.Single((await store.LoadAsync()).Configuration!.Profiles);
    }

    [Fact]
    public async Task InterruptedCommitPreservesBothPrimaryAndBackup()
    {
        var store = new ConfigurationStore(FilePath);
        Assert.True((await store.SaveAsync(Library("First"))).Saved);
        Assert.True((await store.SaveAsync(Library("Second"))).Saved);
        var prior = await File.ReadAllBytesAsync(FilePath);
        var backup = await File.ReadAllBytesAsync(FilePath + ".bak");
        var failing = new ConfigurationStore(FilePath, new FailingCommit());
        Assert.False((await failing.SaveAsync(Library("Third"))).Saved);
        Assert.Equal(prior, await File.ReadAllBytesAsync(FilePath));
        Assert.Equal(backup, await File.ReadAllBytesAsync(FilePath + ".bak"));
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
    }

    [Fact]
    public async Task InvalidSaveCannotReplaceValidConfiguration()
    {
        var store = new ConfigurationStore(FilePath);
        var initial = Library("First");
        Assert.True((await store.SaveAsync(initial)).Saved);
        var bytes = await File.ReadAllBytesAsync(FilePath);
        Assert.False((await store.SaveAsync(initial with { SchemaVersion = 2 })).Saved);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(FilePath));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CorruptPrimaryIsPreservedAndCannotBeSilentlyOverwritten(bool hasBackup)
    {
        var store = new ConfigurationStore(FilePath);
        Assert.True((await store.SaveAsync(Library("First"))).Saved);
        if (hasBackup) Assert.True((await store.SaveAsync(Library("Second"))).Saved);
        await File.WriteAllTextAsync(FilePath, "{ broken");
        var loaded = await store.LoadAsync();
        Assert.Equal(hasBackup ? ConfigurationLoadStatus.BackupAvailable : ConfigurationLoadStatus.Failed, loaded.Status);
        Assert.NotNull(loaded.Error);
        if (hasBackup) Assert.Equal("First", loaded.Configuration!.Profiles[0].Name);
        Assert.False((await store.SaveAsync(Library("Replacement"))).Saved);
        Assert.Equal("{ broken", await File.ReadAllTextAsync(FilePath));
    }

    [Fact]
    public async Task MissingPrimaryWithBackupRequiresRecovery()
    {
        var store = new ConfigurationStore(FilePath);
        Assert.True((await store.SaveAsync(Library("First"))).Saved);
        File.Move(FilePath, FilePath + ".bak");
        Assert.Equal(ConfigurationLoadStatus.BackupAvailable, (await store.LoadAsync()).Status);
        Assert.False((await store.SaveAsync(Library("Replacement"))).Saved);
        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public async Task CancellationBeforeCommitPreservesOriginal()
    {
        var store = new ConfigurationStore(FilePath);
        Assert.True((await store.SaveAsync(Library("Original"))).Saved);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.SaveAsync(Library("New"), cancellation.Token));
        Assert.Equal("Original", (await store.LoadAsync()).Configuration!.Profiles[0].Name);
    }

    [Fact]
    public async Task OversizedFileIsReportedWithoutOverwritingIt()
    {
        Directory.CreateDirectory(directory);
        await File.WriteAllBytesAsync(FilePath, new byte[ConfigurationValidator.MaxBytes + 1]);
        var store = new ConfigurationStore(FilePath);
        Assert.Equal(ConfigurationLoadStatus.Failed, (await store.LoadAsync()).Status);
        Assert.False((await store.SaveAsync(Configuration.Empty)).Saved);
        Assert.Equal(ConfigurationValidator.MaxBytes + 1, new FileInfo(FilePath).Length);
    }

    public void Dispose()
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }

    private sealed class FailingCommit : IAtomicFileCommit
    {
        public void Commit(string temporaryPath, string destinationPath, string backupPath) => throw new IOException("Simulated interruption before replacement.");
    }
}
