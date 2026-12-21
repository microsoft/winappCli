// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Globalization;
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

    internal readonly record struct Render(string Reason, long ElapsedMicroseconds, DateTime Time);

    private sealed class Entry(string component)
    {
        public string Component { get; set; } = component;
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

    internal static void Note(ReactorEventRecord record, DateTime time)
    {
        long id = 0, elapsed = 0;
        string component = "", reason = "";
        foreach (var (name, value) in record.Fields)
        {
            switch (name)
            {
                case "componentId" when value is long l: id = l; break;
                case "component": component = value as string ?? ""; break;
                case "reason": reason = value as string ?? ""; break;
                case "elapsedUs" when value is long us: elapsed = us; break;
            }
        }
        Note(id, component, reason, elapsed, time);
    }

    internal static void Note(long id, string component, string reason, long elapsedMicroseconds, DateTime time)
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
                Entries[id] = entry = new Entry(component);
            }
            // A hot reload can rename the component behind the same id.
            entry.Component = component;
            entry.Count++;
            entry.LastSequence = ++sequence;
            entry.History[entry.Next] = new Render(reason, elapsedMicroseconds, time);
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
    /// The counted component that renders into <paramref name="control"/> (its wrapper, or a host's root content):
    /// the one Reactor maps to that control, preferring the one named <paramref name="name"/> when a root and its first
    /// child share it. 0 when none rendered since counting started. UI thread.
    /// </summary>
    internal static long IdOf(object control, string name, Func<long, object?> resolve)
    {
        (long Id, string Component)[] candidates;
        lock (Gate)
        {
            candidates = [.. Entries.Select(pair => (pair.Key, pair.Value.Component))];
        }
        long other = 0;
        foreach (var (id, component) in candidates.OrderByDescending(candidate => candidate.Component == name))
        {
            if (!ReferenceEquals(resolve(id), control))
            {
                continue;
            }
            if (component == name)
            {
                return id;
            }
            other = other == 0 ? id : -1;
        }
        // Only an unambiguous match under another name (a Reactor that names it differently).
        return other > 0 ? other : 0;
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
    internal static void Write(Utf8JsonWriter w, bool supported, object control, string name, Func<long, object?> resolve)
    {
        if (!supported)
        {
            w.WriteString("state", "unsupported");
            return;
        }
        if (!Counting)
        {
            w.WriteString("state", "off");
            return;
        }
        var (count, recent) = Read(IdOf(control, name, resolve));
        w.WriteString("state", "ok");
        w.WriteNumber("count", count);
        w.WriteStartArray("recent");
        foreach (var render in recent)
        {
            w.WriteStartObject();
            w.WriteString("reason", render.Reason);
            w.WriteNumber("elapsedUs", render.ElapsedMicroseconds);
            w.WriteString("time", render.Time.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture));
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }
}
