using System.Text.Json;
using Microsoft.Diagnostics.Tracing.Etlx;

if (args.Length != 3)
{
    Console.Error.WriteLine("Usage: Export <input.nettrace> <index.etlx> <stacks.json>");
    return 1;
}

if (File.Exists(args[1]) || File.Exists(args[2]))
{
    Console.Error.WriteLine("Choose new output paths for the trace index and stacks.");
    return 1;
}

try
{
    using var trace = new TraceLog(TraceLog.CreateFromEventPipeDataFile(args[0], args[1]));
    var names = new Dictionary<(string Module, string Method), int>();
    var stacks = new Dictionary<(int ThreadId, string Key), int>();
    int total = 0, empty = 0;
    foreach (var ev in trace.Events)
    {
        if (ev.ProviderName != "Microsoft-DotNETCore-SampleProfiler" || (int)ev.ID != 0)
        {
            continue;
        }

        total++;
        List<int> path = [];
        for (var f = ev.CallStack(); f != null; f = f.Caller)
        {
            var addr = f.CodeAddress;
            string method = string.IsNullOrWhiteSpace(addr.FullMethodName) ? "[unresolved]" : addr.FullMethodName;
            var name = (addr.ModuleName, method);
            if (!names.TryGetValue(name, out int id))
            {
                id = names.Count;
                names.Add(name, id);
            }
            path.Add(id);
        }
        if (path.Count == 0)
        {
            empty++;
            continue;
        }

        // TraceEvent walks leaf first. The renderer groups common callers first.
        path.Reverse();
        var key = (ev.ThreadID, string.Join(",", path));
        stacks[key] = stacks.GetValueOrDefault(key) + 1;
    }
    if (stacks.Count == 0)
    {
        Console.Error.WriteLine($"No EventPipe SampleProfiler stacks found ({total} samples, {empty} stackless).");
        return 2;
    }

    var frames = names.OrderBy(x => x.Value).Select(x => new[] { x.Key.Module, x.Key.Method }).ToArray();
    var paths = stacks.Select(p => new
    {
        tid = p.Key.ThreadId,
        n = p.Value,
        ids = p.Key.Key.Split(',').Select(int.Parse).ToArray()
    }).ToArray();
    using var output = new FileStream(args[2], FileMode.CreateNew, FileAccess.Write);
    JsonSerializer.Serialize(output, new { total, empty, lost = trace.EventsLost, frames, paths });
    Console.WriteLine($"samples={total}, stackless={empty}, lost={trace.EventsLost}, unique paths={paths.Length}, unique frames={frames.Length}");
    return 0;
}
catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}
