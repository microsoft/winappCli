using System.Text.Json;

namespace TasksBoard;

/// <summary>Sends the board to the team's sync server.</summary>
public sealed class SyncService
{
    private static readonly string Outbox = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TasksBoard", "outbox.json");

    public async Task<int> SyncAsync(IReadOnlyList<TaskItem> tasks)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Outbox)!);
        await File.WriteAllTextAsync(Outbox, JsonSerializer.Serialize(tasks.Select(t => t.Title)));
        // Stands in for the server round trip until the sync API is live; a real sync takes a few seconds.
        await Task.Delay(TimeSpan.FromSeconds(__SYNC_SECONDS__));
        return tasks.Count;
    }
}
