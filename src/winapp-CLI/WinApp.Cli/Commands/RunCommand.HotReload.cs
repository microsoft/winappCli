// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Spectre.Console;
using WinApp.Cli.Helpers;
using WinApp.Cli.Models;
using WinApp.Cli.Services;
using WinApp.Cli.Services.HotReload;

namespace WinApp.Cli.Commands;

internal partial class RunCommand
{
    public partial class Handler
    {
        private const string PressToRestart = "press R or Ctrl+R to rebuild and restart";

        private readonly HashSet<string> watchNotes = new(StringComparer.Ordinal);

        private bool hotReloadHelperRuns;

        /// <summary>Completes with the key's name ("R", "Ctrl+R") when the developer asks for a restart.</summary>
        private volatile TaskCompletionSource<string> restartKey = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Where the last save's compile error is (Models.cs(16,29)), while it's the latest outcome: a rebuild would fail on it.</summary>
        private volatile string? unresolvedError;

        /// <summary>
        /// <c>winapp run --watch</c> for a WinUI app with XAML pages (engine B): launches the app the way a DevTools run
        /// does, starts the hot reload helper next to it, and prints the helper's one line per save. The app is only
        /// rebuilt and restarted when the developer asks (R or Ctrl+R): a save that needs a restart says so, and the app
        /// keeps running. On a restart the app is stopped, rebuilt and launched again (packaged apps through their
        /// alias), and DevTools attaches again.
        /// </summary>
        /// <param name="launch">Launches one build of the app and waits for it (packaged or not); cancelling stops the app.</param>
        private async Task<int> RunHotReloadAsync(FileInfo csproj, ProjectRunResolution resolution, ProjectRunOptions buildOptions,
            HotReloadCapture capture, Func<ProjectRunResolution, bool, CancellationToken, Task<int>> launch, CancellationToken cancellationToken)
        {
            if (HotReloadCapture.HelperProblem(AppContext.BaseDirectory) is { } problem)
            {
                return Fail(problem, false);
            }
            logger.LogInformation("{Symbol} Watching {Project}: C# edits apply to the running app, and each save says what happened. Press R (or Ctrl+R) to rebuild and restart, Ctrl+C to stop.",
                UiSymbols.Search, csproj.Name);
            ListenForRestartKey();
            hotReloadHelperRuns = true;
            for (var iteration = 1; ; iteration++)
            {
                if (iteration > 1 || !capture.Captured)
                {
                    if (await RebuildAsync(csproj, capture, buildOptions, cancellationToken) is not { } rebuilt)
                    {
                        return -1;
                    }
                    resolution = rebuilt;
                }
                // A key pressed while it was rebuilding is already answered.
                restartKey = new(TaskCreationOptions.RunContinuationsAsynchronously);
                capture.WriteBuildArguments(ProjectRunService.BuildBuildPassArguments(csproj, resolution.BuildOptions ?? buildOptions, "quiet", resolution.CsWinRTMetadata));
                var (pipe, token, environment) = HotReloadCapture.NewSession();
                watchAppEnvironment = environment;
                watchIteration = iteration;
                using var appRun = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var app = launch(resolution, iteration == 1, appRun.Token);
                using var helper = StartHelper(csproj, capture, pipe, token);
                using var containment = ContainProcess(unchecked((uint)helper.Id));
                var helperExited = helper.WaitForExitAsync(CancellationToken.None);
                var first = await Task.WhenAny(app, helperExited, restartKey.Task);
                // A rebuild that would fail on a known error would leave no app: the first press says so, a second one rebuilds.
                while (first == restartKey.Task && Interlocked.Exchange(ref unresolvedError, null) is { } where)
                {
                    PrintWatchLine($"[watch] waiting fix {where} first: the rebuild would fail on it, so the app keeps running (press R or Ctrl+R again to rebuild anyway)");
                    restartKey = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    first = await Task.WhenAny(app, helperExited, restartKey.Task);
                }
                string? key;
                if (first == restartKey.Task)
                {
                    key = await restartKey.Task;
                }
                else if (app.IsCompleted || helper.ExitCode == 0)
                {
                    // The app closed (the helper ends with it), or Ctrl+C.
                    var exitCode = await app;
                    StopHelper(helper);
                    if (cancellationToken.IsCancellationRequested)
                    {
                        return -1;
                    }
                    if (exitCode == 0)
                    {
                        return 0;
                    }
                    // It crashed, perhaps on what was just saved: it starts again when the developer asks.
                    PrintWatchLine($"[watch] waiting {AppEnded(exitCode)}; {PressToRestart}");
                    if (await WaitForRestartKeyAsync(capture, $"the app isn't running; {PressToRestart}", cancellationToken) is not { } again)
                    {
                        return -1;
                    }
                    PrintRestarting(again);
                    continue;
                }
                else
                {
                    // The helper stopped on an error (its last line says which): the app keeps running without live edits.
                    PrintWatchLine($"[watch] waiting live edits stopped; the app keeps running ({PressToRestart})");
                    var pressed = WaitForRestartKeyAsync(capture, $"live edits stopped; {PressToRestart}", appRun.Token);
                    await Task.WhenAny(app, pressed);
                    if (app.IsCompleted)
                    {
                        return cancellationToken.IsCancellationRequested ? -1 : await app;
                    }
                    key = await pressed;
                    if (key is null)
                    {
                        return cancellationToken.IsCancellationRequested ? -1 : await app;
                    }
                }
                PrintRestarting(key);
                appRun.Cancel();
                await app;
                StopHelper(helper);
            }
        }

        private void PrintRestarting(string key) =>
            PrintWatchLine($"[watch] restart requested ({key}): stopping the app, rebuilding it and starting it again");

        /// <summary>
        /// Waits for R or Ctrl+R (the key's name); null when cancelled. Each save meanwhile prints <paramref name="reminder"/>,
        /// so a save never goes unanswered.
        /// </summary>
        private async Task<string?> WaitForRestartKeyAsync(HotReloadCapture capture, string reminder, CancellationToken cancellationToken)
        {
            try
            {
                while (true)
                {
                    var why = await WaitForSaveAsync(capture, cancellationToken);
                    if (why is not null)
                    {
                        return why;
                    }
                    PrintWatchLine($"[watch] waiting {reminder}");
                }
            }
            catch (OperationCanceledException)
            {
                return null;
            }
        }
        /// <summary>Builds the app again, retrying after each save while the build fails; null when cancelled.</summary>
        private async Task<ProjectRunResolution?> RebuildAsync(FileInfo csproj, HotReloadCapture capture, ProjectRunOptions buildOptions, CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    HotReloadCapture.ForgetStaleXamlTypeInfo(csproj);
                    var outcome = await projectRunService.BuildAndResolveAsync(csproj, buildOptions, cancellationToken);
                    if (outcome.Resolution is { } resolution)
                    {
                        return resolution;
                    }
                }
                catch (ProjectRunException ex)
                {
                    logger.LogError("{Symbol} {Message}", UiSymbols.Error, ex.Message);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return null;
                }
                PrintWatchLine("[watch] waiting the rebuild failed; fix the errors above and save. If they aren't in your code, another build (an editor's, for example) may have run at the same time: save again or press R or Ctrl+R");
                try
                {
                    var key = await WaitForSaveAsync(capture, cancellationToken);
                    PrintWatchLine(key is null ? "[watch] restart a file was saved: rebuilding the app" : $"[watch] restart requested ({key}): rebuilding the app");
                }
                catch (OperationCanceledException)
                {
                    return null;
                }
            }
            return null;
        }

        private Process StartHelper(FileInfo csproj, HotReloadCapture capture, string pipe, string token)
        {
            var start = new ProcessStartInfo("dotnet")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = csproj.DirectoryName!,
            };
            foreach (var argument in new[] { "exec", HotReloadCapture.HelperPath(AppContext.BaseDirectory), "--project", csproj.FullName,
                "--capture", capture.Directory, "--pipe", pipe, "--token", token })
            {
                start.ArgumentList.Add(argument);
            }
            var helper = Process.Start(start) ?? throw new InvalidOperationException("Could not start the hot reload helper.");
            unresolvedError = null;
            helper.OutputDataReceived += (_, e) =>
            {
                if (e.Data is { } line)
                {
                    if (line.StartsWith("[watch] ", StringComparison.Ordinal) && !line.StartsWith("[watch] note", StringComparison.Ordinal))
                    {
                        unresolvedError = CompileErrorLocation(line);
                    }
                    PrintWatchLine(line);
                }
            };
            helper.ErrorDataReceived += (_, e) => { if (e.Data is { } line) { logger.LogDebug("{Line}", line); } };
            helper.BeginOutputReadLine();
            helper.BeginErrorReadLine();
            return helper;
        }

        private static void StopHelper(Process helper)
        {
            if (!helper.HasExited)
            {
                helper.Kill(entireProcessTree: true);
            }
            helper.WaitForExit();
        }

        private void PrintWatchLine(string line)
        {
            // A note about the whole session (C# hot reload unsupported on this SDK) is said once, not after every restart.
            if (line.StartsWith("[watch] note:", StringComparison.Ordinal) && !watchNotes.Add(line))
            {
                return;
            }
            if (Console.IsOutputRedirected)
            {
                // For tools that read the output: one line per outcome, never wrapped.
                ansiConsole.Profile.Out.Writer.WriteLine(line);
                ansiConsole.Profile.Out.Writer.Flush();
                return;
            }
            var color = line.StartsWith("[watch] applied", StringComparison.Ordinal) || line.StartsWith("[watch] ready", StringComparison.Ordinal) ? "green"
                : line.StartsWith("[watch] restart", StringComparison.Ordinal) || line.StartsWith("[watch] waiting", StringComparison.Ordinal) ||
                    line.StartsWith("[watch] not applied", StringComparison.Ordinal) ||
                    line.StartsWith("[watch] note", StringComparison.Ordinal) ? "yellow"
                : line.StartsWith("[watch] error", StringComparison.Ordinal) ? "red"
                : null;
            ansiConsole.MarkupLine(color is null ? Markup.Escape(line) : $"[{color}]{Markup.Escape(line)}[/]");
        }

        /// <summary>
        /// Listens for R or Ctrl+R for the rest of the session. On redirected input (tools, the watch journeys) only the
        /// Ctrl+R character (0x12) counts, as with dotnet watch: other text there isn't a key press.
        /// </summary>
        private void ListenForRestartKey()
        {
            new Thread(() =>
            {
                try
                {
                    while (true)
                    {
                        var key = Console.IsInputRedirected
                            ? Console.In.Read() switch { < 0 => throw new EndOfStreamException(), 0x12 => "Ctrl+R", _ => null }
                            : RestartKeyName(Console.ReadKey(intercept: true));
                        if (key is not null)
                        {
                            restartKey.TrySetResult(key);
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException)
                {
                    // No input to read (it ended, or there's no console): saves still restart when they need to.
                }
            }) { IsBackground = true, Name = "watch restart key" }.Start();
        }

        /// <summary>How the app ended: an exit code in the Windows error range (0xC000027B, a XAML error nobody handled) is a crash.</summary>
        internal static string AppEnded(int exitCode) => unchecked((uint)exitCode) >= 0xC0000000
            ? $"the app crashed (exit code 0x{unchecked((uint)exitCode):X8})"
            : $"the app exited (exit code {exitCode})";

        /// <summary>For a save's outcome line, where its C# or XAML compile error is (Models.cs(16,29)); null for other outcomes.</summary>
        internal static string? CompileErrorLocation(string line) =>
            CompileErrorLine().Match(line) is { Success: true } match ? match.Groups["where"].Value : null;

        [System.Text.RegularExpressions.GeneratedRegex(@"^\[watch\] error (?<where>\S.*?\(\d+(,\d+)?\)): (CS|WMC)\d+:")]
        private static partial System.Text.RegularExpressions.Regex CompileErrorLine();

        /// <summary>The restart key's name for a key press in winapp's terminal: R (any case) or Ctrl+R; null for others.</summary>
        internal static string? RestartKeyName(ConsoleKeyInfo key) => key.Key != ConsoleKey.R ? null : key.Modifiers switch
        {
            ConsoleModifiers.Control => "Ctrl+R",
            0 or ConsoleModifiers.Shift => "R",
            _ => null,
        };

        /// <summary>
        /// Completes when a source file is saved in the app's folder or a project it references (null), or R or Ctrl+R is
        /// pressed (the key's name).
        /// </summary>
        private async Task<string?> WaitForSaveAsync(HotReloadCapture capture, CancellationToken cancellationToken)
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var saved = WaitForSourceSaveAsync(capture.SourceFolders(), stop.Token);
            var pressed = restartKey.Task;
            try
            {
                if (await Task.WhenAny(saved, pressed).WaitAsync(cancellationToken) != saved)
                {
                    restartKey = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    return await pressed;
                }
            }
            finally
            {
                stop.Cancel();
            }
            // Let the editor finish writing, and any files saved with it.
            await Task.Delay(300, cancellationToken);
            return null;
        }

        /// <summary>Completes when a source file (not under bin or obj) changes in one of <paramref name="folders"/>.</summary>
        internal static async Task WaitForSourceSaveAsync(IEnumerable<string> folders, CancellationToken cancellationToken)
        {
            var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var watchers = new List<FileSystemWatcher>();
            try
            {
                foreach (var folder in folders)
                {
                    var watcher = new FileSystemWatcher(folder) { IncludeSubdirectories = true };
                    void OnChange(object sender, FileSystemEventArgs e)
                    {
                        var parts = Path.GetRelativePath(folder, e.FullPath).Split(Path.DirectorySeparatorChar);
                        if (Path.GetExtension(e.FullPath).ToLowerInvariant() is ".cs" or ".xaml" or ".csproj" or ".resw" or ".appxmanifest" &&
                            !parts.SkipLast(1).Any(p => p.Equals("bin", StringComparison.OrdinalIgnoreCase) || p.Equals("obj", StringComparison.OrdinalIgnoreCase)))
                        {
                            saved.TrySetResult();
                        }
                    }
                    watcher.Changed += OnChange;
                    watcher.Created += OnChange;
                    watcher.Deleted += OnChange;
                    watcher.Renamed += OnChange;
                    watcher.EnableRaisingEvents = true;
                    watchers.Add(watcher);
                }
                await saved.Task.WaitAsync(cancellationToken);
            }
            finally
            {
                watchers.ForEach(w => w.Dispose());
            }
        }
    }
}
