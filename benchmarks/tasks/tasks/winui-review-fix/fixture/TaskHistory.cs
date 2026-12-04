namespace TasksBoard;

/// <summary>When tasks were completed. The history can hold years of entries, so count it off the UI thread.</summary>
public sealed class TaskHistory
{
    private readonly List<DateTime> _completed = new();

    public TaskHistory()
    {
        var now = DateTime.Now;
        for (var i = 0; i < __DONE_RECENT__; i++) _completed.Add(now.AddHours(-(i * 7 + 1)));
        for (var i = 0; i < 40; i++) _completed.Add(now.AddDays(-(10 + i * 3)));
    }

    public int CountCompletedThisWeek()
    {
        var since = DateTime.Now.AddDays(-7);
        return _completed.Count(d => d >= since);
    }
}
