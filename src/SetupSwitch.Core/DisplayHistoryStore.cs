using System.Collections.Immutable;
using System.Text.Json;

namespace SetupSwitch.Core;

public sealed record DisplayHistory(int Version, ImmutableArray<ConnectedDisplay> Displays);
public sealed record DisplayHistoryResult(ImmutableArray<ConnectedDisplay> Displays, string? Error = null);

// Device metadata only; kept separate from profile settings and never used as proof of connection.
public sealed class DisplayHistoryStore(string path, IAtomicFileCommit? commit = null)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly IAtomicFileCommit commit = commit ?? new AtomicFileCommit();
    private ImmutableArray<ConnectedDisplay> saved = [];
    private ImmutableArray<ConnectedDisplay> known = [];
    private bool loaded;
    private string? readError;
    public const int MaximumDisplays = 256;

    public async Task<DisplayHistoryResult> RememberAsync(ImmutableArray<ConnectedDisplay> observed, CancellationToken token = default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try { return await Task.Run(() => Remember(observed, token), token).ConfigureAwait(false); }
        finally { gate.Release(); }
    }

    private DisplayHistoryResult Remember(ImmutableArray<ConnectedDisplay> observed, CancellationToken token)
    {
        if (!loaded)
        {
            try
            {
                if (File.Exists(path))
                {
                    using var stream = File.OpenRead(path);
                    if (stream.Length > ConfigurationValidator.MaxBytes) throw new JsonException();
                    var bytes = new byte[checked((int)stream.Length)];
                    stream.ReadExactly(bytes);
                    var history = ConfigurationJson.DeserializeDocument<DisplayHistory>(bytes);
                    if (history.Version != 1 || !Valid(history.Displays)) throw new JsonException();
                    saved = history.Displays;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            { readError = "Display history could not be read; the existing file was preserved. Current discovery still works."; }
            loaded = true;
            known = saved;
        }
        if (observed.IsDefault) return new(known, readError); // Load only.
        if (!Valid(observed)) return new(known, "Display history received invalid or ambiguous device identities.");
        var merged = known.ToDictionary(d => d.DevicePath, StringComparer.OrdinalIgnoreCase);
        foreach (var display in observed) merged[display.DevicePath] = display;
        if (merged.Count > MaximumDisplays) return new(known, "Display history is full (256 devices); existing entries were retained.");
        var next = merged.Values.OrderBy(d => d.DevicePath, StringComparer.OrdinalIgnoreCase).ToImmutableArray();
        // Keep observations across disconnects even if persistence fails. Only a successful
        // commit advances saved, so a later observation retries the complete pending history.
        known = next;
        if (readError is not null) return new(next, readError);
        if (saved.SequenceEqual(next)) return new(saved);
        string? temporary = null;
        try
        {
            var bytes = ConfigurationJson.SerializeDocument(new DisplayHistory(1, next));
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            token.ThrowIfCancellationRequested();
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { stream.Write(bytes); stream.Flush(true); }
            token.ThrowIfCancellationRequested();
            commit.Commit(temporary, path, path + ".bak");
            saved = next;
            return new(saved);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return new(next, "Display history could not be saved; previous history was retained. Discovery will retry on a later update."); }
        finally
        {
            if (temporary is not null)
                try { File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static bool Valid(ImmutableArray<ConnectedDisplay> displays) => !displays.IsDefault && displays.Length <= MaximumDisplays &&
        displays.All(d => d is not null && d.DevicePath is { Length: > 0 and <= 512 } &&
            d.DevicePath.StartsWith(@"\\?\DISPLAY#", StringComparison.OrdinalIgnoreCase) && !d.DevicePath.Any(char.IsControl) &&
            !string.IsNullOrWhiteSpace(d.Name) && d.Name.Length <= 128 && !d.Name.Any(char.IsControl)) &&
        displays.Select(d => d.DevicePath).Distinct(StringComparer.OrdinalIgnoreCase).Count() == displays.Length;
}
