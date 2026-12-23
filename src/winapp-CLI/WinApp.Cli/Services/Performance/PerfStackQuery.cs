// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text;
using System.Text.Json;

namespace WinApp.Cli.Services.Performance;

internal sealed record PerfStackSummary(
    string Source, string CaptureState, long SelectedObservations, long RankedSamples,
    long ExternalSamplesExcluded, long ErrorSamplesExcluded, long MissingStackSamples,
    long SamplesWithUnresolvedFrames, long TruncatedStacks, int? EventsLost,
    long CaptureErrors, bool SizeLimited, string? Error);

internal static class PerfStackQuery
{
    public static bool IsStackView(string view) => view == "managed-cpu";

    public static PerfQueryResult Execute(PerfCaptureDocument capture, PerfQueryOptions options)
    {
        PerfQuery.Validate(options);
        if (!capture.Finalized || capture.Target is null || capture.ReadyQpc is not { } origin)
        {
            throw new InvalidDataException("Stop the capture before querying stacks.");
        }
        const string source = PerfStackModes.Managed;
        if (capture.StackMode != source)
        {
            throw new InvalidDataException($"This capture has no {source} stacks. Record again with --stacks {source} or --profile-stacks {source}.");
        }
        var metadata = PerfStackCapture.Load(capture.Directory);
        ValidateMetadata();
        var status = metadata.Managed;
        var file = new FileInfo(Path.Join(capture.Directory, "stacks", PerfStackModes.SampleFile));
        if (status.State == "failed" || !ValidSamples())
        {
            if (!File.Exists(Path.Join(capture.Directory, "stacks", "managed.nettrace")))
            {
                throw new InvalidDataException("Stack evidence is missing, unfinished, or does not match its SHA-256, " +
                    "and the raw managed.nettrace needed to rebuild it is unavailable. " + status.Error);
            }
            PerfStackWorker.Rebuild(capture);
            metadata = PerfStackCapture.Load(capture.Directory);
            ValidateMetadata();
            status = metadata.Managed;
            file.Refresh();
            if (!ValidSamples())
            {
                throw new InvalidDataException("Rebuilt stack evidence does not match its SHA-256.");
            }
        }

        void ValidateMetadata()
        {
            if (metadata.SchemaVersion != 1 || metadata.CaptureId != capture.Id || metadata.Pid != capture.Target.Pid ||
                metadata.CreationUtc != capture.Target.CreationUtc || metadata.Frequency != capture.Frequency || metadata.Mode != capture.StackMode)
            {
                throw new InvalidDataException("Stack evidence identity or clock does not match this capture.");
            }
        }

        bool ValidSamples() => file.Exists && file.Length <= PerfStackModes.MaximumFileBytes && status.Sha256 is not null &&
            PerfStackModes.HashFile(file.FullName) == status.Sha256;

        double Relative(long qpc) => (qpc - origin) * 1000.0 / capture.Frequency;
        double? Marker(string? name) => name is null ? null :
            Relative(capture.Markers.SingleOrDefault(marker => marker.Name == name)?.Qpc
                ?? throw new ArgumentException($"Marker '{name}' was not recorded."));
        var start = status.StartQpc is { } first ? Relative(first) : 0;
        var end = status.EndQpc is { } last ? Relative(last) : start;
        var from = options.FromMs ?? Marker(options.FromMarker) ?? Math.Max(0, start);
        var to = options.ToMs ?? Marker(options.ToMarker) ??
            Math.Min(end, capture.StopQpc is { } stopped ? Relative(stopped) : end);
        if (!double.IsFinite(from) || !double.IsFinite(to) || from >= to)
        {
            throw new ArgumentException("The selected stack range must be finite and increasing.");
        }
        var selfCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var inclusiveCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        long selected = 0, ranked = 0, external = 0, errors = 0, missing = 0, unresolved = 0, truncated = 0;
        var selfBounded = false;
        var inclusiveBounded = false;
        foreach (var sample in ReadSamples(file.FullName))
        {
            var time = Relative(sample.Qpc);
            if (time < from || time >= to || options.Thread is { } thread && sample.ThreadId != thread)
            {
                continue;
            }
            selected++;
            if (sample.Type == "external")
            {
                external++;
                continue;
            }
            if (sample.Type != source || sample.Error is not null)
            {
                errors++;
                continue;
            }
            if (sample.Frames.Length == 0)
            {
                missing++;
                continue;
            }
            ranked++;
            unresolved += sample.UnresolvedFrames > 0 ? 1 : 0;
            truncated += sample.Truncated ? 1 : 0;
            if (options.Sort == "count")
            {
                AddCount(selfCounts, PathName(sample.Frames), ref selfBounded);
                continue;
            }
            if (!sample.Frames[0].StartsWith("[unresolved:", StringComparison.Ordinal))
            {
                AddCount(selfCounts, sample.Frames[0], ref selfBounded);
            }
            foreach (var name in sample.Frames.Distinct(StringComparer.Ordinal))
            {
                if (!name.StartsWith("[unresolved:", StringComparison.Ordinal))
                {
                    AddCount(inclusiveCounts, name, ref inclusiveBounded);
                }
            }
        }
        var reasons = new List<string>();
        if (!metadata.Finalized || status.State != "completed")
        {
            reasons.Add($"The {source} collector is {status.State}. {status.Error}");
        }
        if (from < start || to > end)
        {
            reasons.Add("The selected range extends beyond this stack source's recording.");
        }
        if (errors > 0 || missing > 0 || unresolved > 0 || truncated > 0)
        {
            reasons.Add("Selected stacks include errors, missing frames, unresolved symbols, or truncation.");
        }
        if (selfBounded || inclusiveBounded)
        {
            reasons.Add("The ranking reached its 20,000 distinct-row limit; narrow the range or select a thread.");
        }
        var counts = options.Sort == "inclusive" ? inclusiveCounts : selfCounts;
        var ordered = counts.OrderByDescending(row => row.Value)
            .ThenByDescending(row => options.Sort == "self" ? inclusiveCounts.GetValueOrDefault(row.Key) : 0)
            .ThenBy(row => row.Key, StringComparer.Ordinal).ToList();
        var result = new PerfQueryResult
        {
            CaptureId = capture.Id, View = options.View, Range = new(from, to), Offset = options.Offset,
            Rows = ordered.Skip(options.Offset).Take(options.Limit).Select(row => new PerfQueryRow
            {
                Id = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(row.Key)))[..16],
                Kind = "managed-execution-samples",
                Name = row.Key, Count = row.Value,
                StackSelfSamples = options.Sort == "count" ? null : SampleCount(selfCounts, row.Key, selfBounded),
                StackInclusiveSamples = options.Sort == "count" ? null : SampleCount(inclusiveCounts, row.Key, inclusiveBounded),
            }).ToList(),
            Total = ordered.Count,
            NextOffset = (long)options.Offset + options.Limit < ordered.Count ? options.Offset + options.Limit : null,
            Coverage = new(reasons.Count == 0, "Stack collection starts after process attachment, not at launch.",
                0, null, null, [], reasons.ToArray()),
            StackSamples = new(source, status.State, selected, ranked, external, errors, missing, unresolved,
                truncated, status.EventsLost, status.Errors, status.SizeLimited, status.Error),
            Limitations =
            [
                "Managed execution samples exclude External observations. They do not measure exact CPU milliseconds or cover native C++ execution.",
                "Sampling can miss short calls. Inclusive counts overlap; recursion is counted once per observation.",
                "Stack collection adds overhead; compare recordings made with the same collection settings.",
                "All ranges are half-open [from, to), aligned to the capture QPC clock. No CPU milliseconds or per-function CPU percentages are inferred.",
            ],
        };
        PerfQuery.Fit(result, options.MaxBytes);
        return result;
    }

    private static void AddCount(Dictionary<string, int> counts, string name, ref bool bounded)
    {
        if (counts.TryGetValue(name, out var count))
        {
            counts[name] = count + 1;
        }
        else if (counts.Count < 20000)
        {
            counts[name] = 1;
        }
        else
        {
            bounded = true;
        }
    }

    private static int? SampleCount(Dictionary<string, int> counts, string name, bool bounded) =>
        counts.TryGetValue(name, out var count) ? count : bounded ? null : 0;

    internal static IEnumerable<PerfStackSample> ReadSamples(string path)
    {
        using var reader = File.OpenText(path);
        var buffer = new char[PerfStackModes.MaximumRowCharacters];
        var length = 0;
        while (reader.Read() is var character && character != -1)
        {
            if (character != '\n')
            {
                if (length == buffer.Length)
                {
                    throw new InvalidDataException("A stack evidence row exceeds its bounded frame encoding.");
                }
                buffer[length++] = (char)character;
                continue;
            }
            var sample = JsonSerializer.Deserialize(buffer.AsSpan(0, length), PerfStackJsonContext.Default.PerfStackSample)
                ?? throw new InvalidDataException("Empty stack evidence row.");
            if (sample.Frames is null || sample.Frames.Length > PerfStackModes.MaximumFrames ||
                sample.Frames.Any(frame => frame is null || frame.Length > PerfStackModes.MaximumNameLength) ||
                sample.UnresolvedFrames < 0 || sample.UnresolvedFrames > sample.Frames.Length)
            {
                throw new InvalidDataException("Invalid bounded stack evidence.");
            }
            yield return sample;
            length = 0;
        }
        if (length != 0)
        {
            throw new InvalidDataException("Stack evidence ends in an incomplete row.");
        }
    }

    private static string PathName(string[] frames)
    {
        var path = string.Join(" -> ", frames.Reverse());
        return path.Length <= 4096 ? path :
            "[path truncated:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..16] +
            "] " + path[^4000..];
    }
}
