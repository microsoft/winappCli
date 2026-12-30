// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using WinApp.Cli.Services.Performance;

namespace WinApp.PerfCollector;

internal sealed class PerfMethodMap
{
    private const int MaximumMethods = 131072;
    private const int MaximumNameCharacters = 8 * 1024 * 1024;
    private readonly List<Method> methods = [];
    private readonly Dictionary<Identity, Method> active = [];
    private ulong[] maximumEnds = [];
    private int nameCharacters;
    internal bool SizeLimited { get; private set; }

    internal sealed class Method(ulong start, ulong end, Identity identity, string name, bool truncated,
        long from, bool rundown)
    {
        internal ulong Start { get; } = start;
        internal ulong End { get; } = end;
        internal Identity Identity { get; } = identity;
        internal string Name { get; } = name;
        internal bool Truncated { get; } = truncated;
        internal long From { get; } = from;
        internal long To { get; set; } = long.MaxValue;
        internal bool Rundown { get; } = rundown;
    }

    internal readonly record struct Identity(ulong MethodId, ulong ModuleId, ulong RejitId, ulong Start, ulong End);

    internal void Add(ulong start, ulong end, ulong methodId, ulong moduleId, ulong rejitId, string name,
        long timestamp, bool rundown, bool unload)
    {
        if (SizeLimited)
        {
            return;
        }
        var identity = new Identity(methodId, moduleId, rejitId, start, end);
        if (!rundown && unload && active.Remove(identity, out var loaded))
        {
            loaded.To = timestamp;
            return;
        }
        if (!rundown && !unload && active.TryGetValue(identity, out var previous) &&
            previous.Name == PerfStackModes.BoundName(name))
        {
            return;
        }
        if (methods.Count >= MaximumMethods || nameCharacters + Math.Min(name.Length, PerfStackModes.MaximumNameLength) >
            MaximumNameCharacters)
        {
            SizeLimited = true;
            active.Clear();
            return;
        }
        var method = new Method(start, end, identity, PerfStackModes.BoundName(name),
            name.Length > PerfStackModes.MaximumNameLength, rundown || unload ? long.MinValue : timestamp, rundown);
        nameCharacters += method.Name.Length;
        if (!rundown)
        {
            if (unload)
            {
                method.To = timestamp;
            }
            else
            {
                // Duplicate loads or code-version records without a matching unload remain
                // overlapping candidates. Resolve refuses conflicting identities/names.
                active[identity] = method;
            }
        }
        methods.Add(method);
    }

    internal void Complete()
    {
        active.Clear();
        methods.Sort((left, right) => left.Start.CompareTo(right.Start));
        maximumEnds = new ulong[methods.Count];
        ulong end = 0;
        for (var i = 0; i < methods.Count; i++)
        {
            end = Math.Max(end, methods[i].End);
            maximumEnds[i] = end;
        }
    }

    internal Method? Resolve(ulong address, long timestamp)
    {
        if (SizeLimited)
        {
            return null;
        }
        var low = 0;
        var high = methods.Count;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (methods[middle].Start <= address)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }
        Method? runtime = null;
        Method? fallback = null;
        var hasRuntime = false;
        var conflictingRundown = false;
        var latestLoad = long.MinValue;
        for (var i = low - 1; i >= 0 && maximumEnds[i] > address; i--)
        {
            var candidate = methods[i];
            if (address >= candidate.End)
            {
                continue;
            }
            if (candidate.Rundown)
            {
                conflictingRundown |= fallback is not null && !SameMethod(fallback, candidate);
                fallback = candidate;
            }
            else
            {
                hasRuntime = true;
                if (candidate.From <= timestamp)
                {
                    latestLoad = Math.Max(latestLoad, candidate.From);
                }
                // QPC alone cannot order a sample against a same-tick load/unload.
                if (candidate.From < timestamp && timestamp < candidate.To)
                {
                    if (runtime is not null && !SameMethod(runtime, candidate))
                    {
                        return null;
                    }
                    runtime = candidate;
                }
            }
        }
        // A rundown name has no load timestamp. Never backdate a later runtime load
        // into earlier samples, or guess between conflicting rundown code ranges.
        if (!hasRuntime)
        {
            return conflictingRundown ? null : fallback;
        }
        // A missing unload must not resurrect an older name after a later
        // overlapping method has loaded and subsequently unloaded.
        if (runtime is not null && runtime.From < latestLoad)
        {
            return null;
        }
        if (runtime is not null && runtime.To == long.MaxValue && fallback is not null &&
            (conflictingRundown || !SameMethod(runtime, fallback)))
        {
            return null;
        }
        return runtime;
    }

    private static bool SameMethod(Method left, Method right) =>
        left.Identity == right.Identity && left.Name == right.Name;
}
