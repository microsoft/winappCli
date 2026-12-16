// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.CommandLine;
using System.Diagnostics;
using WinApp.Cli.Services;

namespace WinApp.Cli.Commands;

internal sealed class ProfilerCommand : Command, IShortDescription
{
    internal const string Verb = "profiler";
    public string ShortDescription => "Run the standalone WinUI Profiler";

    public ProfilerCommand() : base(Verb, "Run the standalone WinUI Profiler. First use builds the pinned tool; subsequent calls use the per-user cache. All arguments after profiler go to the tool.") { }

    internal static int FindVerb(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            var token = args[i];
            if (token == Verb) { return i; }
            var split = token.IndexOfAny(['=', ':']);
            switch (split < 0 ? token : token[..split])
            {
                case "--verbose": case "-v": case "--quiet": case "-q": case "--json":
                    if (split < 0 && i + 1 < args.Length && bool.TryParse(args[i + 1], out _)) { i++; }
                    break;
                case "--caller": case "--project-framework": case "--on":
                    if (split < 0) { i++; }
                    break;
                default:
                    return -1;
            }
        }
        return -1;
    }

    internal void BindInvocation(string[] tail, Func<ProfilerToolCache> cache)
    {
        Options.Add(WinAppRootCommand.QuietOption);
        Options.Add(WinAppRootCommand.VerboseOption);
        Options.Add(WinAppRootCommand.JsonOption);
        SetAction((_, _) => RunAsync(tail, cache));
    }

    private static async Task<int> RunAsync(string[] args, Func<ProfilerToolCache> cache)
    {
        using var setup = new CancellationTokenSource();
        void OnCancel(object? sender, ConsoleCancelEventArgs e)
        {
            e.Cancel = true;
            setup.Cancel();
        }
        Console.CancelKeyPress += OnCancel;
        try
        {
            var start = new ProcessStartInfo(await cache().ResolveAsync(setup.Token)) { UseShellExecute = false };
            foreach (var arg in args) { start.ArgumentList.Add(arg); }
            setup.Token.ThrowIfCancellationRequested();
            using var child = Process.Start(start) ?? throw new IOException("Could not start the cached WinUI Profiler.");
            // Ctrl+C reaches the child on the shared console. Let it finalize its recording.
            await child.WaitForExitAsync();
            return child.ExitCode;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("WinUI Profiler setup canceled. Run the command again to retry.");
            return 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Could not run WinUI Profiler: {ex.Message}");
            return 1;
        }
        finally { Console.CancelKeyPress -= OnCancel; }
    }
}
