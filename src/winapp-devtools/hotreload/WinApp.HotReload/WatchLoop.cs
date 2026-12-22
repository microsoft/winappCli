// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Threading.Channels;

namespace WinApp.HotReload;

/// <summary>
/// Watches the app's files and turns saves into one outcome line each: <c>[watch] applied|unchanged|not applied|waiting|error|restart needed</c>.
/// A save is handled once the files settle (no change for 100 ms, each changed file stable for 100 ms). A save that
/// fails, waits or needs a restart is printed after 300 ms more of quiet: an editor's rename or an agent writing files
/// one by one passes through states that don't compile, and only the final one counts. None of them changes the app:
/// the next save handles a failed save's files again (a rude edit's too, and without them when the save doesn't need
/// them), and a save that needs a restart is remembered
/// (later saves still apply, and say so) until the developer restarts the app with R or Ctrl+R in winapp's terminal.
/// </summary>
internal sealed class WatchLoop : IDisposable
{
    private static readonly string[] Extensions = [".cs", ".xaml", ".csproj", ".resw", ".appxmanifest"];
    private static readonly string[] BuildFiles = ["Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props"];
    private static readonly string[] Excluded = ["bin", "obj", ".git", ".vs", "node_modules"];
    internal static TimeSpan Quiet = TimeSpan.FromMilliseconds(100);
    internal static TimeSpan Stable = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(25);
    internal static TimeSpan QuietBeforeFailure = TimeSpan.FromMilliseconds(300);
    public const string PressToRestart = "press R or Ctrl+R to rebuild and restart";

    private readonly List<string> _roots;
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly Channel<string> _changes = Channel.CreateUnbounded<string>();
    private readonly Dictionary<string, string> _hashes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Starts watching right away, so saves made while the engine loads aren't missed.</summary>
    /// <param name="asBuilt">For a file, the copy of it the running app was compiled from, if the build kept one.</param>
    public WatchLoop(IEnumerable<string> roots, Func<string, string?> asBuilt)
    {
        _roots = [.. roots.Where(Directory.Exists)];
        foreach (var root in _roots)
        {
            var watcher = new FileSystemWatcher(root)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            watcher.Changed += (_, e) => Enqueue(e.FullPath);
            watcher.Created += (_, e) => Enqueue(e.FullPath);
            watcher.Deleted += (_, e) => Enqueue(e.FullPath);
            watcher.Renamed += (_, e) => { Enqueue(e.OldFullPath); Enqueue(e.FullPath); };
            watcher.EnableRaisingEvents = true;
            _watchers.Add(watcher);
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Where(IsWatched))
            {
                // Compared with what the app was compiled from: a file saved since then is a change to handle first.
                var built = asBuilt(file) is { } copy && File.Exists(copy) ? Hash(copy) : null;
                var now = Hash(file);
                lock (_hashes)
                {
                    _hashes[file] = built ?? now;
                }
                if (built is not null && built != now)
                {
                    _changes.Writer.TryWrite(file);
                }
            }
        }
    }

    public bool IsWatched(string path)
    {
        var name = Path.GetFileName(path);
        if (!Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase) && !BuildFiles.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }
        var root = _roots.FirstOrDefault(r => ProjectGraph.IsUnder(path, r));
        return root is not null && !Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar).SkipLast(1)
            .Any(part => Excluded.Contains(part, StringComparer.OrdinalIgnoreCase));
    }

    private void Enqueue(string path)
    {
        if (IsWatched(path))
        {
            _changes.Writer.TryWrite(path);
        }
    }

    /// <summary>Handles saves until the app exits (returns 0). It never restarts the app: a save that needs it says so.</summary>
    public async Task<int> RunAsync(Save save, CancellationToken cancellationToken)
    {
        // The files of a save that failed are handled again with the next save, so a fix doesn't drop the rest of it.
        var retry = new List<string>();
        // The files of saves that need a restart: later saves still apply, and say these wait for it.
        var restartNeeded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // The same compile error twice in a row may come from hot reload's own state, which a rebuild clears.
        string? lastError = null;
        // A rude edit that waits for R, and its save's files: a later save is tried with them (it may fix the edit), then
        // without them (it may not need it). A save that needs it says it waits behind it, not that it caused it.
        string? pendingRestart = null;
        var held = new List<string>();
        try
        {
            while (true)
            {
                var batch = await NextBatchAsync(cancellationToken).ConfigureAwait(false);
                if (batch.Count == 0)
                {
                    continue;
                }
                var saved = batch.ToList();
                batch.AddRange(retry.Concat(held).Distinct(StringComparer.OrdinalIgnoreCase).Where(f => !batch.Contains(f, StringComparer.OrdinalIgnoreCase)));
                var clock = Stopwatch.StartNew();
                SaveResult result;
                while (true)
                {
                    result = await HandleAsync(save, batch, cancellationToken).ConfigureAwait(false);
                    if (result.Outcome is not (Outcome.Error or Outcome.Waiting or Outcome.Restart) ||
                        !await MoreChangesAsync(batch, QuietBeforeFailure, cancellationToken).ConfigureAwait(false))
                    {
                        break;
                    }
                }
                var heldBack = false;
                if (result is { Outcome: Outcome.Restart, UntilRestart: false } && result.Detail == pendingRestart &&
                    batch.Except(held, StringComparer.OrdinalIgnoreCase).ToList() is { Count: > 0 } rest &&
                    await HandleAsync(save, rest, cancellationToken).ConfigureAwait(false) is { Outcome: Outcome.Applied or Outcome.Unchanged } alone)
                {
                    (result, batch, heldBack) = (alone, rest, true);
                }
                var notes = new List<string>(result.Notes ?? []);
                // Only a compile error (C# or the XAML compiler's) can come from hot reload's own state; a markup error the
                // running app found (a missing StaticResource) is about the files.
                if (result.Outcome == Outcome.Error && result.Detail == lastError && System.Text.RegularExpressions.Regex.IsMatch(result.Detail, @": (CS|WMC)\d+:"))
                {
                    notes.Add($"the same error came back; if your code builds, the error may come from hot reload's state: {PressToRestart}");
                }
                lastError = result.Outcome == Outcome.Error ? result.Detail : null;
                if (result.Outcome == Outcome.Restart)
                {
                    restartNeeded.UnionWith(batch);
                    if (batch.Count > 1)
                    {
                        notes.Add($"nothing from this save is in the app yet ({string.Join(", ", batch.Select(Path.GetFileName))})");
                    }
                }
                else if (result.Outcome is Outcome.Applied or Outcome.Unchanged)
                {
                    restartNeeded.ExceptWith(batch);
                    if (result.Outcome == Outcome.Applied)
                    {
                        // C# hot reload applies every C# file as saved, so one that waited (beside a rude edit since undone) went in too.
                        restartNeeded.RemoveWhere(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && File.Exists(f) && !(heldBack && held.Contains(f, StringComparer.OrdinalIgnoreCase)));
                    }
                }
                if (result.Outcome != Outcome.Restart && restartNeeded.Count > 0)
                {
                    notes.Add($"still waiting for a restart: {string.Join(", ", restartNeeded.Select(Path.GetFileName).Order(StringComparer.OrdinalIgnoreCase))} ({PressToRestart})");
                }
                var seconds = clock.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture);
                var rude = result is { Outcome: Outcome.Restart, UntilRestart: false };
                var newFiles = saved.Except(held, StringComparer.OrdinalIgnoreCase).ToList();
                var behind = rude && result.Detail == pendingRestart && newFiles.Count > 0;
                if (rude || (result.Outcome is Outcome.Applied or Outcome.Unchanged && !heldBack))
                {
                    (pendingRestart, held) = rude ? (result.Detail, behind ? held : batch) : (null, []);
                }
                Console.WriteLine(result.Outcome == Outcome.Restart
                    ? behind
                        ? $"[watch] restart needed (pending) {result.Detail}; {string.Join(", ", newFiles.Select(Path.GetFileName))} waits behind it ({PressToRestart}, or undo that change) ({seconds} s)"
                        : $"[watch] restart needed {result.Detail}; the app keeps running ({PressToRestart}) ({seconds} s)"
                    : $"[watch] {(result.Outcome == Outcome.NotApplied ? "not applied" : result.Outcome.ToString().ToLowerInvariant())} {result.Detail} ({seconds} s)");
                foreach (var note in notes)
                {
                    Console.WriteLine($"  note: {note}");
                }
                // A rude edit or a markup change the app can't take yet is handled again with the next save: that save may
                // fix it (the C# that follows a renamed x:Name), and then both apply together.
                // A rude edit's save is held (above); a save that waits behind it is tried again, with it, next time.
                retry = result.Outcome is Outcome.Error or Outcome.Waiting || behind ? batch : [];
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return 0;
        }
    }
    private static async Task<SaveResult> HandleAsync(Save save, List<string> batch, CancellationToken cancellationToken)
    {
        try
        {
            return await save.RunAsync(batch, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // .NET's hot reload compiler can fail on a change it accepts (for example, removing many named elements:
            // dotnet/roslyn crashes on a moved field next to a partial method); a rebuild applies it.
            Console.Error.WriteLine(ex);
            return new SaveResult(Outcome.Restart, $"{string.Join(", ", batch.Select(Path.GetFileName))}: .NET hot reload hit an internal error on this change " +
                "(details with --verbose); it takes effect when the app restarts");
        }
    }

    /// <summary>
    /// Waits <paramref name="wait"/> for more saves; true (with them added to the batch) when a file's content changed.
    /// A file only touched (a build can rewrite files unchanged) isn't a save: handling the batch again would repeat it,
    /// and print nothing.
    /// </summary>
    private async Task<bool> MoreChangesAsync(List<string> batch, TimeSpan wait, CancellationToken cancellationToken)
    {
        using var quiet = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        quiet.CancelAfter(wait);
        try
        {
            while (true)
            {
                await _changes.Reader.WaitToReadAsync(quiet.Token).ConfigureAwait(false);
                if (await NextBatchAsync(cancellationToken).ConfigureAwait(false) is { Count: > 0 } more)
                {
                    batch.AddRange(more.Where(f => !batch.Contains(f, StringComparer.OrdinalIgnoreCase)));
                    return true;
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>The next settled save: the files whose content changed.</summary>
    private async Task<List<string>> NextBatchAsync(CancellationToken cancellationToken)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { await _changes.Reader.ReadAsync(cancellationToken).ConfigureAwait(false) };
        var stamps = new Dictionary<string, ((long, DateTime) Stamp, DateTime Since)>(StringComparer.OrdinalIgnoreCase);
        var lastEvent = DateTime.UtcNow;
        while (true)
        {
            while (_changes.Reader.TryRead(out var path))
            {
                files.Add(path);
                lastEvent = DateTime.UtcNow;
            }
            var now = DateTime.UtcNow;
            var settled = now - lastEvent >= Quiet;
            foreach (var file in files)
            {
                var stamp = Stamp(file);
                if (!stamps.TryGetValue(file, out var seen) || seen.Stamp != stamp)
                {
                    stamps[file] = (stamp, now);
                }
                settled &= now - stamps[file].Since >= Stable;
            }
            if (settled)
            {
                break;
            }
            await Task.Delay(Poll, cancellationToken).ConfigureAwait(false);
        }
        lock (_hashes)
        {
            return [.. files.Where(file =>
            {
                var hash = File.Exists(file) ? Hash(file) : "";
                var changed = _hashes.TryGetValue(file, out var previous) ? previous != hash : hash.Length > 0;
                _hashes[file] = hash;
                return changed;
            })];
        }
    }

    private static (long, DateTime) Stamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? (info.Length, info.LastWriteTimeUtc) : (-1, default);
        }
        catch (IOException)
        {
            return (-2, DateTime.UtcNow);
        }
    }

    private static string Hash(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return Convert.ToHexString(SHA256.HashData(stream));
            }
            catch (FileNotFoundException)
            {
                return "";
            }
            catch (IOException) when (attempt < 10)
            {
                Thread.Sleep(30);
            }
        }
    }

    public void Dispose()
    {
        foreach (var watcher in _watchers)
        {
            watcher.Dispose();
        }
    }
}
