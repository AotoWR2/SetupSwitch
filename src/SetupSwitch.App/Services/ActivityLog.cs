using System.Text;
using System.IO;
using System.Text.Json;
using SetupSwitch.Core;

namespace SetupSwitch.App.Services;

public sealed record ActivityEntry(DateTimeOffset Time, string Profile, string Action, string Target, string Outcome, string Detail);

public sealed class ActivityLog(string directory)
{
    private const int FileLimit = 2560 * 1024;
    private readonly SemaphoreSlim gate = new(1, 1);
    public async Task<string?> AppendAsync(IReadOnlyList<ActivityEntry> entries)
    {
        if (entries.Count == 0) return null;
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                try
                {
                    Directory.CreateDirectory(directory);
                    var path = Path.Combine(directory, "activity.jsonl");
                    foreach (var entry in entries)
                    {
                        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(entry) + Environment.NewLine);
                        if (bytes.Length > FileLimit) continue;
                        if (File.Exists(path) && new FileInfo(path).Length + bytes.Length > FileLimit)
                            File.Move(path, path + ".1", true);
                        using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
                        stream.Write(bytes);
                    }
                    return (string?)null;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { return "Activity could not be written. Check access and free space in the SetupSwitch data folder."; }
            }).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }
}
