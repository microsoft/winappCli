// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;

namespace WinApp.DevTools.Managed;

/// <summary>
/// How often each Reactor component rendered and why, from Reactor's <c>ComponentRendered</c> events, for the
/// inspector's Component section. Counts only while an inspector asks for them (the window is open), starts over each
/// time counting starts, keeps at most <see cref="MaximumComponents"/> components (dropping the one that rendered
/// longest ago) and forgets components that unmounted.
/// </summary>
internal static class ReactorRenderCounts
{
    internal const int MaximumComponents = 2048;
    internal const int HistoryLength = 8;

    internal readonly record struct Render(string Reason, long ElapsedMicroseconds);

    private sealed class Entry
    {
        public long Count;
        public long LastSequence;
        public readonly Render[] History = new Render[HistoryLength];
        public int Next;
    }

    private static readonly object Gate = new();
    private static readonly Dictionary<long, Entry> Entries = [];
    private static bool counting;
    private static bool pruneScheduled;
    private static long sequence;

    internal static bool Counting
    {
        get { lock (Gate) { return counting; } }
    }

    internal static int Tracked
    {
        get { lock (Gate) { return Entries.Count; } }
    }

    /// <summary>Starts counting from zero, or stops and forgets every count.</summary>
    internal static void SetCounting(bool on)
    {
        lock (Gate)
        {
            if (counting == on)
            {
                return;
            }
            counting = on;
            Entries.Clear();
        }
    }

    internal static void Note(ReactorEventRecord record)
    {
        long id = 0, elapsed = 0;
        var reason = "";
        foreach (var (name, value) in record.Fields)
        {
            switch (name)
            {
                case "componentId" when value is long l: id = l; break;
                case "reason": reason = value as string ?? ""; break;
                case "elapsedUs" when value is long us: elapsed = us; break;
            }
        }
        Note(id, reason, elapsed);
    }

    internal static void Note(long id, string reason, long elapsedMicroseconds)
    {
        if (id == 0)
        {
            return;
        }
        lock (Gate)
        {
            if (!counting)
            {
                return;
            }
            if (!Entries.TryGetValue(id, out var entry))
            {
                if (Entries.Count >= MaximumComponents)
                {
                    Entries.Remove(Entries.MinBy(pair => pair.Value.LastSequence).Key);
                }
                Entries[id] = entry = new Entry();
            }
            entry.Count++;
            entry.LastSequence = ++sequence;
            entry.History[entry.Next] = new Render(reason, elapsedMicroseconds);
            entry.Next = (entry.Next + 1) % HistoryLength;
        }
    }

    /// <summary>
    /// A component unmounted (Reactor's unmount event carries no id): once the render pass that unmounted it is over,
    /// drop the counted components whose control is gone.
    /// </summary>
    internal static void NoteUnmount()
    {
        lock (Gate)
        {
            if (!counting || Entries.Count == 0 || pruneScheduled)
            {
                return;
            }
            pruneScheduled = true;
        }
        if (Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread() is not { } queue ||
            !queue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                try { Prune(id => ReactorEvents.RenderHighlights.Control(id) is not null); }
                catch (Exception ex)
                {
                    // Runs on the app's dispatcher: keep the counts rather than end the app.
                    System.Diagnostics.Trace.TraceWarning("Reactor render count prune failed: {0}", ex.GetType().Name);
                    lock (Gate) { pruneScheduled = false; }
                }
            }))
        {
            lock (Gate) { pruneScheduled = false; }
        }
    }

    /// <summary>Drops the components <paramref name="mounted"/> says are gone. UI thread.</summary>
    internal static void Prune(Func<long, bool> mounted)
    {
        long[] ids;
        lock (Gate)
        {
            pruneScheduled = false;
            ids = [.. Entries.Keys];
        }
        var gone = ids.Where(id => !mounted(id)).ToList();
        lock (Gate)
        {
            foreach (var id in gone)
            {
                Entries.Remove(id);
            }
        }
    }

    /// <summary>
    /// What Reactor knows about rendered components: the control a component id renders into on this UI thread (null
    /// once it unmounted or when another thread owns it), the id of the component whose wrapper a control is (0 for
    /// none; never a host root's id), a control's parent, a key that is the same for two managed wrappers of one
    /// control, and whether a control is a host that renders a root of its own.
    /// </summary>
    internal sealed record Lookup(Func<long, object?> Control, Func<object, long> IdAt, Func<object, object?> Parent,
        Func<object, object> Identity, Func<object, bool> IsHost);

    // A host root is described at its outer anchors too (the host control, its content target), a few levels above
    // the content Reactor maps its id to.
    private const int MaximumRootDepth = 16;

    /// <summary>
    /// The counted id of the component Reactor describes at <paramref name="control"/>. A component's wrapper maps
    /// straight to its id. A host root has no such mapping, and its content is often also its first child's wrapper:
    /// it is the counted id no wrapper claims whose control is <paramref name="control"/> or nearest inside it, without
    /// crossing into another host's root. 0 when it has not rendered since counting started. UI thread.
    /// </summary>
    internal static long IdOf(object control, bool isRoot, Lookup reactor)
    {
        if (!isRoot)
        {
            return reactor.IdAt(control);
        }
        long[] ids;
        lock (Gate)
        {
            ids = [.. Entries.Keys];
        }
        var selected = reactor.Identity(control);
        long best = 0;
        var bestDepth = int.MaxValue;
        foreach (var id in ids)
        {
            if (reactor.Control(id) is not { } content || reactor.IdAt(content) == id)
            {
                continue;
            }
            var at = content;
            for (var depth = 0; at is not null && depth < Math.Min(bestDepth, MaximumRootDepth); depth++, at = reactor.Parent(at))
            {
                if (Equals(reactor.Identity(at), selected))
                {
                    best = id;
                    bestDepth = depth;
                    break;
                }
                // A root inside a nested host belongs to that host, not to a root above it.
                if (reactor.IsHost(at))
                {
                    break;
                }
            }
        }
        return best;
    }

    /// <summary>How many times the component rendered since counting started, and its last renders, newest first.</summary>
    internal static (long Count, IReadOnlyList<Render> Recent) Read(long id)
    {
        lock (Gate)
        {
            if (!Entries.TryGetValue(id, out var entry))
            {
                return (0, []);
            }
            var recent = new List<Render>(HistoryLength);
            for (var i = 1; i <= Math.Min(entry.Count, HistoryLength); i++)
            {
                recent.Add(entry.History[(entry.Next - i + HistoryLength) % HistoryLength]);
            }
            return (entry.Count, recent);
        }
    }

    /// <summary>
    /// The <c>reactorrenders</c> answer for the component that renders <paramref name="control"/>: <c>off</c> while
    /// nothing counts, <c>unsupported</c> for a Reactor without <c>ComponentRendered</c>, else its count and last renders.
    /// </summary>
    internal static void Write(Utf8JsonWriter w, object control, bool isRoot, Lookup? reactor)
    {
        if (reactor is null)
        {
            w.WriteString("state", "unsupported");
            return;
        }
        if (!Counting)
        {
            w.WriteString("state", "off");
            return;
        }
        var (count, recent) = Read(IdOf(control, isRoot, reactor));
        w.WriteString("state", "ok");
        w.WriteNumber("count", count);
        w.WriteStartArray("recent");
        foreach (var render in recent)
        {
            w.WriteStartObject();
            w.WriteString("reason", render.Reason);
            w.WriteNumber("elapsedUs", render.ElapsedMicroseconds);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }
}
