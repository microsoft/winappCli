// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinApp.Cli.Services.Performance;

internal static class PerfStackModes
{
    public const string None = "none";
    public const string Managed = "managed";
    public const string SampleFile = "managed.ndjson";
    public const long MaximumFileBytes = 64L * 1024 * 1024;
    public const int MaximumFrames = 128;
    public const int MaximumNameLength = 256;
    public const int MaximumRowCharacters = MaximumFrames * MaximumNameLength * 6 + 4096;

    public static bool IsValid(string mode) => mode is None or Managed;

    public static string BoundName(string name) => name.Length <= MaximumNameLength ? name :
        name[..220] + "[truncated:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..16] + "]";

    public static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}

internal sealed record PerfStackSample(
    long Qpc, uint ThreadId, string Type, string[] Frames,
    int UnresolvedFrames = 0, bool Truncated = false, string? Error = null);

internal sealed record PerfStackSource(
    string State = "not-recorded", long? StartQpc = null, long? EndQpc = null,
    long Samples = 0, long Errors = 0,
    int? EventsLost = null, bool SizeLimited = false, string? Sha256 = null, string? Error = null,
    long? AttachBeforeQpc = null, long? AttachAfterQpc = null, long? TraceStartQpc = null);

internal sealed class PerfStackCapture
{
    public int SchemaVersion { get; set; } = 1;
    public required string CaptureId { get; init; }
    public int Pid { get; init; }
    public DateTime CreationUtc { get; init; }
    public long Frequency { get; init; }
    public string Mode { get; init; } = PerfStackModes.None;
    public bool Finalized { get; set; }
    public PerfStackSource Managed { get; set; } = new();

    public static PerfStackCapture Load(string directory)
    {
        var path = Path.Join(directory, "stacks", "capture.json");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > 262144)
        {
            throw new InvalidDataException("Stack metadata exceeds 256 KiB.");
        }
        return JsonSerializer.Deserialize(stream, PerfStackJsonContext.Default.PerfStackCapture)
            ?? throw new InvalidDataException("Empty stack metadata.");
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    NumberHandling = JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)]
[JsonSerializable(typeof(PerfStackCapture))]
[JsonSerializable(typeof(PerfStackSample))]
internal sealed partial class PerfStackJsonContext : JsonSerializerContext;
