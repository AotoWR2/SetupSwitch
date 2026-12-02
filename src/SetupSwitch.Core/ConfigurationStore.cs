using System.Text.Json;

namespace SetupSwitch.Core;

public enum ConfigurationLoadStatus { Missing, Loaded, BackupAvailable, Failed }
public sealed record ConfigurationLoadResult(ConfigurationLoadStatus Status, Configuration? Configuration,
    string? Error = null);
public sealed record ConfigurationSaveResult(bool Saved, string? Error = null);

// Small injection point to simulate interruption at the atomic commit boundary.
public interface IAtomicFileCommit
{
    void Commit(string temporaryPath, string destinationPath, string backupPath);
}

public sealed class AtomicFileCommit : IAtomicFileCommit
{
    public void Commit(string temporaryPath, string destinationPath, string backupPath)
    {
        if (File.Exists(destinationPath)) File.Replace(temporaryPath, destinationPath, backupPath);
        else File.Move(temporaryPath, destinationPath);
    }
}

public sealed class ConfigurationStore
{
    private readonly string path;
    public string FilePath => path;
    private readonly IAtomicFileCommit commit;
    private readonly SemaphoreSlim gate = new(1, 1);
    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SetupSwitch", "configuration.json");

    public ConfigurationStore(string path, IAtomicFileCommit? commit = null)
    {
        this.path = Path.GetFullPath(path);
        this.commit = commit ?? new AtomicFileCommit();
    }

    public async Task<ConfigurationLoadResult> LoadAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await Task.Run(Load, cancellationToken).ConfigureAwait(false); }
        finally { gate.Release(); }
    }

    private ConfigurationLoadResult Load()
    {
        try { return new(ConfigurationLoadStatus.Loaded, Read(path)); }
        catch (FileNotFoundException)
        {
            if (!File.Exists(path + ".bak")) return new(ConfigurationLoadStatus.Missing, Configuration.Empty);
            return ReadBackup("Primary configuration is missing; review the backup before recovery.");
        }
        catch (DirectoryNotFoundException) { return new(ConfigurationLoadStatus.Missing, Configuration.Empty); }
        catch (Exception ex) when (IsExpected(ex))
        {
            return ReadBackup("Primary configuration is unreadable or invalid; it has been preserved.");
        }
    }

    private ConfigurationLoadResult ReadBackup(string error)
    {
        try { return new(ConfigurationLoadStatus.BackupAvailable, Read(path + ".bak"), error); }
        catch (Exception ex) when (IsExpected(ex)) { return new(ConfigurationLoadStatus.Failed, null, error + " No valid backup is available."); }
    }

    public async Task<ConfigurationSaveResult> SaveAsync(Configuration configuration, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await Task.Run(() => Save(configuration, cancellationToken), cancellationToken).ConfigureAwait(false); }
        finally { gate.Release(); }
    }

    private ConfigurationSaveResult Save(Configuration configuration, CancellationToken cancellationToken)
    {
        string? temporary = null;
        try
        {
            var bytes = ConfigurationJson.Serialize(configuration);
            var current = Load();
            if (current.Status is ConfigurationLoadStatus.BackupAvailable or ConfigurationLoadStatus.Failed)
                return new(false, "Resolve configuration recovery before saving; existing files were preserved.");
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            commit.Commit(temporary, path, path + ".bak");
            return new(true);
        }
        catch (Exception ex) when (IsExpected(ex) || ex is ArgumentException)
        {
            // Avoid logging input/arguments via exception text.
            return new(false, "Configuration could not be saved (" + ex.GetType().Name + "). Previous data was retained.");
        }
        finally
        {
            if (temporary is not null)
            {
                try { File.Delete(temporary); }
                catch (IOException) { /* A leftover temp file is never considered a configuration. */ }
                catch (UnauthorizedAccessException) { /* Preserve for diagnosis if cleanup is denied. */ }
            }
        }
    }

    private static Configuration Read(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > ConfigurationValidator.MaxBytes) throw new JsonException("Configuration exceeds 1 MiB.");
        using var buffer = new MemoryStream();
        var block = new byte[8192];
        int count;
        while ((count = stream.Read(block)) != 0)
        {
            if (buffer.Length + count > ConfigurationValidator.MaxBytes) throw new JsonException("Configuration exceeds 1 MiB.");
            buffer.Write(block, 0, count);
        }
        return ConfigurationJson.Deserialize(buffer.ToArray());
    }

    private static bool IsExpected(Exception ex) => ex is IOException or UnauthorizedAccessException or JsonException;
}
