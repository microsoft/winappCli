// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Globalization;
using System.Security.Principal;

namespace WinApp.Cli.Services.Performance;

internal sealed class PerfStackWorker : IDisposable
{
    private readonly Process process;
    private readonly Task<string> errors;
    private readonly PerfCaptureDocument capture;

    internal static string ExecutablePath => Path.Join(AppContext.BaseDirectory, "perf-collector", "WinApp.PerfCollector.exe");

    internal static void Rebuild(PerfCaptureDocument capture)
    {
        if (!File.Exists(ExecutablePath))
        {
            throw new FileNotFoundException("Rebuilding stacks requires the bundled performance collector. Build or reinstall the complete winapp package.", ExecutablePath);
        }
        var start = new ProcessStartInfo(ExecutablePath)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        foreach (var argument in new[]
        {
            "rebuild", capture.Directory,
            Math.Min(capture.MaxSizeMiB * 1024L * 1024, PerfStackModes.MaximumFileBytes).ToString(CultureInfo.InvariantCulture),
        })
        {
            start.ArgumentList.Add(argument);
        }
        using var decoder = Process.Start(start) ?? throw new InvalidOperationException("The stack decoder did not start.");
        var errors = decoder.StandardError.ReadToEndAsync();
        _ = decoder.StandardOutput.ReadToEndAsync();
        if (!decoder.WaitForExit(60000))
        {
            decoder.Kill();
            decoder.WaitForExit(5000);
            throw new InvalidDataException("Rebuilding stacks exceeded 60 seconds. Retain the raw stack artifacts.");
        }
        if (decoder.ExitCode != 0)
        {
            throw new InvalidDataException("Could not rebuild managed samples from the retained trace. " +
                errors.GetAwaiter().GetResult());
        }
    }

    internal static void ValidateRequest(string stacks, string mode)
    {
        if (!PerfStackModes.IsValid(stacks))
        {
            throw new ArgumentException("Stack collection must be none or managed.");
        }
        if (stacks == PerfStackModes.None)
        {
            return;
        }
        using var identity = WindowsIdentity.GetCurrent();
        if (mode != PerfProfileModes.Attach || new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
        {
            throw new ArgumentException("Stack collection runs without elevation. Use --profile-mode attach and a non-administrator terminal.");
        }
        if (!File.Exists(ExecutablePath))
        {
            throw new FileNotFoundException("The bundled performance collector is missing. Build or reinstall the complete winapp package.", ExecutablePath);
        }
    }

    public PerfStackWorker(PerfCaptureDocument capture)
    {
        this.capture = capture;
        ValidateRequest(capture.StackMode, capture.Mode);
        var target = capture.Target ?? throw new InvalidOperationException("Bind the target before collecting stacks.");
        var start = new ProcessStartInfo(ExecutablePath)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        foreach (var argument in new[]
        {
            target.Pid.ToString(CultureInfo.InvariantCulture), target.CreationUtc.Ticks.ToString(CultureInfo.InvariantCulture),
            capture.Id, Path.Join(capture.Directory, "stacks"), capture.StackMode,
            capture.DurationSec.ToString(CultureInfo.InvariantCulture), capture.MaxSizeMiB.ToString(CultureInfo.InvariantCulture),
        })
        {
            start.ArgumentList.Add(argument);
        }
        process = Process.Start(start) ?? throw new InvalidOperationException("The performance collector did not start.");
        errors = process.StandardError.ReadToEndAsync();
        _ = process.StandardOutput.ReadToEndAsync();
        var until = Stopwatch.GetTimestamp() + 15 * Stopwatch.Frequency;
        try
        {
            while (true)
            {
                if (TryRead() is { } status && status.Managed.State is not ("starting" or "not-recorded"))
                {
                    if (status.Managed.State == "failed")
                    {
                        capture.Warnings.Add("Managed stack collection did not start: " + status.Managed.Error);
                    }
                    return;
                }
                if (process.HasExited || Stopwatch.GetTimestamp() >= until)
                {
                    throw new InvalidOperationException("Stack collector readiness failed. " +
                        (errors.IsCompletedSuccessfully ? errors.Result : "The collector did not become ready in 15 seconds."));
                }
                Thread.Sleep(25);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public PerfStackCapture? TryRead()
    {
        try
        {
            var status = PerfStackCapture.Load(capture.Directory);
            if (status.CaptureId != capture.Id || status.Pid != capture.Target!.Pid ||
                status.CreationUtc != capture.Target.CreationUtc || status.Frequency != capture.Frequency)
            {
                throw new InvalidDataException("Stack collector identity or clock does not match the capture.");
            }
            return status;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }

    public string? Stop()
    {
        if (!process.HasExited)
        {
            try
            {
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // A collector may finish its duration or size bound before the controller stops it.
            }
            if (!process.WaitForExit(60000))
            {
                process.Kill();
                process.WaitForExit(5000);
                return "The owned stack collector exceeded its shutdown deadline. Retain the raw stack artifacts.";
            }
        }
        var status = TryRead();
        return process.ExitCode != 0 || status?.Finalized != true
            ? "Stack collection did not finalize. " + (errors.IsCompletedSuccessfully ? errors.Result : "")
            : status.Managed.State != "completed"
                ? "Stack collection is partial. " + status.Managed.Error : null;
    }

    public void Dispose()
    {
        if (!process.HasExited)
        {
            process.StandardInput.Close();
        }
        process.Dispose();
    }
}
