// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.Tracing;
using System.Text.Json;

namespace WinApp.DevTools.Managed;

/// <summary>
/// The components Reactor rendered on this UI thread while one DevTools action ran, and why, from its
/// <c>ComponentRendered</c> events. Listens only for the length of the action, because the event costs something on
/// every render. Reactor writes the event on the thread that renders, so another UI thread's renders are left out.
/// </summary>
internal sealed class ReactorRenderRecording : EventListener
{
    internal const int MaximumEntries = 100;
    internal const int MaximumTextLength = 200;

    // The native relay rejects a write answer over 64 KiB, which would report a change that was made as failed. The
    // answer also carries the value set, so the list takes only what is left, with room for one more entry.
    internal const int MaximumAnswerBytes = 60 * 1024;

    private const EventKeywords RenderDetail = (EventKeywords)0x4000;

    // Field initializers run before EventListener's constructor, which already calls OnEventSourceCreated.
    private readonly int thread = Environment.CurrentManagedThreadId;
    private readonly List<(string Component, string Reason)> order = [];
    private readonly Dictionary<(string Component, string Reason), int> counts = [];
    private EventSource? source;
    private bool dropped;
    private bool stopped;

    /// <summary>
    /// Runs <paramref name="body"/> with renders recorded (null when this Reactor does not report them) until it
    /// answers through the callback it is given or throws.
    /// </summary>
    internal static void During(bool available, Action<string> done, Action<ReactorRenderRecording?, Action<string>> body)
    {
        var recording = available ? new ReactorRenderRecording() : null;
        try
        {
            body(recording, json =>
            {
                recording?.Stop();
                done(json);
            });
        }
        catch
        {
            recording?.Stop();
            throw;
        }
    }

    internal void Stop()
    {
        if (stopped)
        {
            return;
        }
        stopped = true;
        if (source is { } s)
        {
            DisableEvents(s);
        }
        Dispose();
        ReactorEvents.ReleaseRenderDetail();
    }

    protected override void OnEventSourceCreated(EventSource eventSource)
    {
        if (eventSource.Name == "Microsoft-UI-Reactor")
        {
            source = eventSource;
            EnableEvents(eventSource, EventLevel.Verbose, RenderDetail);
        }
    }

    protected override void OnEventWritten(EventWrittenEventArgs eventData)
    {
        if (stopped || Environment.CurrentManagedThreadId != thread || eventData.EventName != "ComponentRendered")
        {
            return;
        }
        try
        {
            Note(Text("componentName"), Text("reason"));
        }
        catch (Exception ex)
        {
            // Never let a DevTools fault surface through Reactor's EventSource.
            System.Diagnostics.Trace.TraceWarning("Reactor render recording failed: {0}", ex.GetType().Name);
        }

        string Text(string name) =>
            eventData.PayloadNames?.IndexOf(name) is >= 0 and var index ? eventData.Payload?[index] as string ?? "" : "";
    }

    internal void Note(string component, string reason)
    {
        var key = (Shorten(component), Shorten(reason));
        if (counts.TryGetValue(key, out var count))
        {
            counts[key] = count + 1;
            return;
        }
        if (order.Count >= MaximumEntries)
        {
            dropped = true;
            return;
        }
        order.Add(key);
        counts[key] = 1;
    }

    private static string Shorten(string text) => text.Length > MaximumTextLength ? text[..MaximumTextLength] : text;

    /// <summary>
    /// <c>renders</c>: one entry per component name and reason, in the order they first rendered.
    /// <c>rendersIncomplete</c> only when some may be missing: the app had not settled, or the list was cut. Writes
    /// neither when the rest of the answer leaves no room.
    /// </summary>
    internal void Write(Utf8JsonWriter w, bool settled)
    {
        bool Full() => w.BytesCommitted + w.BytesPending > MaximumAnswerBytes;
        if (Full())
        {
            return;
        }
        var cut = dropped;
        w.WriteStartArray("renders");
        foreach (var key in order)
        {
            if (Full())
            {
                cut = true;
                break;
            }
            w.WriteStartObject();
            w.WriteString("component", key.Component);
            w.WriteString("reason", key.Reason);
            w.WriteNumber("count", counts[key]);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        if (!settled || cut)
        {
            w.WriteBoolean("rendersIncomplete", true);
        }
    }
}
