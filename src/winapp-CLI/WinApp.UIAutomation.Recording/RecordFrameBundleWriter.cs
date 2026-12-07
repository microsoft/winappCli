// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using SkiaSharp;

using Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation;

namespace Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation.Recording;

internal interface IRecordFrameSink : IAsyncDisposable
{
    ValueTask WriteAsync(ReadOnlyMemory<byte> bgra, RecordFrameSample sample, CancellationToken cancellationToken);
    Task<RecordFrameArtifactResult> CompleteAsync(RecordFrameCompletion completion);
    Task AbortAsync();
}

internal sealed class RecordFrameBundleConfiguration
{
    public const long DefaultMaximumBundleBytes = RecordingArtifactPublisher.DefaultMaximumFrameBundleBytes;

    public required string FinalDirectory { get; init; }
    public required string VideoPath { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }

    /// <summary>
    /// With automatic padding, how a window-only image (<see cref="RecordFrameSample.WindowOnly"/>) sits in a
    /// <see cref="Width"/>×<see cref="Height"/> frame.
    /// </summary>
    public RecordTrimPlan? WindowCrop { get; init; }

    /// <summary>0xRRGGBB around a window-only image when it is put back into a padded frame.</summary>
    public int Background { get; init; }
    public required RecordFrameRequestManifest Requested { get; init; }
    public required ILogger Logger { get; init; }
    public CaptureCoordinates? Coordinates { get; init; }
    public long MaximumBundleBytes { get; init; } = DefaultMaximumBundleBytes;
}

internal sealed class RecordFrameCompletion
{
    public required string Status { get; init; }
    public required string StopReason { get; init; }

    /// <summary>
    /// Wall-clock instant capture began. Supplied at completion because it is the same instant the
    /// capture clock starts, which is only known once artifact setup is done.
    /// </summary>
    public required DateTimeOffset StartedUtc { get; init; }
    public required long ElapsedMs { get; init; }
    public required double AchievedFps { get; init; }
    public required double CadenceRatio { get; init; }
    public required string VideoStatus { get; init; }
    public required int VideoFrameCount { get; init; }
    public long? VideoFileSize { get; init; }
    public string? PublicationDirectory { get; init; }

    /// <summary>When set, the images and the pointer positions in the index are cut down to match the trimmed video.</summary>
    public RecordTrimPlan? Trim { get; init; }
}

internal sealed class RecordFrameBundleWriter : IRecordFrameSink
{
    internal const int JpegQuality = 85;
    private const long ManifestByteReserve = 1024L * 1024;
    private const int QueueCapacity = 1;

    internal static Func<RecordFrameBundleConfiguration, IRecordFrameSink> s_create =
        configuration => new RecordFrameBundleWriter(configuration);
    internal static Func<byte[], int, int, byte[]> s_encodeJpeg = EncodeJpeg;

    internal static void ResetTestSeams()
    {
        s_create = configuration => new RecordFrameBundleWriter(configuration);
        s_encodeJpeg = EncodeJpeg;
    }

    private readonly RecordFrameBundleConfiguration _configuration;
    private readonly string _stagingDirectory;
    private readonly string _framesDirectory;
    private readonly string _indexPath;
    private readonly Channel<QueuedFrame> _channel;
    private readonly StreamWriter _indexWriter;
    private readonly Task _worker;
    private readonly long _maximumBundleBytes;
    private readonly long _dataByteLimit;
    private readonly CancellationTokenSource _lifetimeCts = new();
    // Images saved at window size; written by the worker, read after it finishes.
    private readonly HashSet<string> _windowOnlyFiles = new(StringComparer.OrdinalIgnoreCase);
    private int _sampleCount;
    private int _imageCount;
    private long _imageBytes;
    private long _indexBytes;
    private long _lastIndexedElapsedMs;
    private int _truncated;
    private bool _indexDisposed;
    private bool _published;
    private bool _aborted;

    public int SampleCount => Volatile.Read(ref _sampleCount);
    public int ImageCount => Volatile.Read(ref _imageCount);
    public bool IsTruncated => Volatile.Read(ref _truncated) != 0;

    internal RecordFrameBundleWriter(RecordFrameBundleConfiguration configuration)
    {
        _configuration = configuration;
        if (configuration.MaximumBundleBytes <= ManifestByteReserve)
        {
            throw new ArgumentOutOfRangeException(
                nameof(configuration),
                $"Frame artifact byte limit must exceed the {ManifestByteReserve / 1024 / 1024} MiB manifest reserve.");
        }
        _maximumBundleBytes = configuration.MaximumBundleBytes;
        _dataByteLimit = configuration.MaximumBundleBytes - ManifestByteReserve;
        if (Path.Exists(configuration.FinalDirectory))
        {
            throw new IOException($"Frame artifact directory already exists: {configuration.FinalDirectory}");
        }

        var parent = Path.GetDirectoryName(configuration.FinalDirectory);
        if (string.IsNullOrEmpty(parent))
        {
            throw new IOException("Frame artifact directory must have a parent directory.");
        }

        Directory.CreateDirectory(parent);
        var leaf = Path.GetFileName(configuration.FinalDirectory);
        if (string.IsNullOrEmpty(leaf) || Path.IsPathRooted(leaf))
        {
            throw new IOException("Frame artifact directory must end with a valid directory name.");
        }
        var stagingName = $".{leaf}.{Guid.NewGuid():N}.staging";
        _stagingDirectory = Path.Join(parent, stagingName);
        _framesDirectory = Path.Join(_stagingDirectory, "frames");
        _indexPath = Path.Join(_stagingDirectory, "frames.ndjson");

        try
        {
            Directory.CreateDirectory(_framesDirectory);
            _indexWriter = new StreamWriter(
                new FileStream(_indexPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            _indexWriter.NewLine = "\n";

            _channel = Channel.CreateBounded<QueuedFrame>(new BoundedChannelOptions(QueueCapacity)
            {
                SingleReader = true,
                SingleWriter = true,
                FullMode = BoundedChannelFullMode.Wait,
                AllowSynchronousContinuations = false,
            });
            _worker = Task.Run(ProcessFramesAsync);
        }
        catch
        {
            DeleteStagingDirectory();
            throw;
        }
    }

    public async ValueTask WriteAsync(
        ReadOnlyMemory<byte> bgra,
        RecordFrameSample sample,
        CancellationToken cancellationToken)
    {
        var (width, height) = ImageSize(sample.WindowOnly);
        var expectedBytes = checked(width * height * 4);
        if (bgra.Length != expectedBytes)
        {
            throw new ArgumentException(
                $"Frame buffer is {bgra.Length} bytes; expected {expectedBytes}.",
                nameof(bgra));
        }
        if (IsTruncated)
        {
            return;
        }

        try
        {
            while (await _channel.Writer.WaitToWriteAsync(cancellationToken).ConfigureAwait(false))
            {
                // Clone only after capacity is available to keep buffering bounded.
                var queuedFrame = new QueuedFrame(bgra.ToArray(), sample);
                if (_channel.Writer.TryWrite(queuedFrame))
                {
                    return;
                }
            }

            await _worker.ConfigureAwait(false);
            throw new ChannelClosedException();
        }
        catch (ChannelClosedException)
        {
            await _worker.ConfigureAwait(false);
            throw;
        }
    }

    public async Task<RecordFrameArtifactResult> CompleteAsync(RecordFrameCompletion completion)
    {
        if (_published)
        {
            throw new InvalidOperationException("Frame artifact bundle has already been published.");
        }
        if (_aborted)
        {
            throw new InvalidOperationException("Frame artifact bundle has already been aborted.");
        }

        _channel.Writer.TryComplete();
        await _worker.ConfigureAwait(false);
        await DisposeIndexWriterAsync().ConfigureAwait(false);
        if (completion.Trim is { } trim)
        {
            await TrimBundleAsync(trim).ConfigureAwait(false);
        }
        var imageWidth = completion.Trim?.OutputWidth ?? _configuration.Width;
        var imageHeight = completion.Trim?.OutputHeight ?? _configuration.Height;

        var indexBytes = new FileInfo(_indexPath).Length;
        var timingElapsedMs = IsTruncated
            ? Math.Max(1, Volatile.Read(ref _lastIndexedElapsedMs))
            : completion.ElapsedMs;
        var timingAchievedFps = IsTruncated
            ? SampleCount * 1000.0 / timingElapsedMs
            : completion.AchievedFps;
        var timingCadenceRatio = IsTruncated
            ? timingAchievedFps / _configuration.Requested.Fps
            : completion.CadenceRatio;
        var manifest = new RecordFrameBundleManifest
        {
            Coordinates = _configuration.Coordinates,
            Status = completion.Status == "complete" && IsTruncated
                ? "truncated"
                : completion.Status,
            StartedUtc = completion.StartedUtc,
            CompletedUtc = DateTimeOffset.UtcNow,
            StopReason = completion.StopReason,
            Requested = _configuration.Requested,
            Timing = new RecordFrameTimingManifest
            {
                ElapsedMs = timingElapsedMs,
                SampleCount = SampleCount,
                ImageCount = ImageCount,
                RepeatedSampleCount = SampleCount - ImageCount,
                AchievedFps = timingAchievedFps,
                CadenceRatio = timingCadenceRatio,
            },
            Video = new RecordFrameVideoManifest
            {
                Path = _configuration.VideoPath,
                Status = completion.VideoStatus,
                FrameCount = completion.VideoFrameCount,
                FileSize = completion.VideoFileSize,
            },
            Frames = new RecordFrameImagesManifest
            {
                Width = imageWidth,
                Height = imageHeight,
                Truncated = IsTruncated,
                ByteLimit = _maximumBundleBytes,
            },
        };

        var manifestPath = Path.Join(_stagingDirectory, "manifest.json");
        var manifestJson = JsonSerializer.Serialize(
            manifest,
            RecordingJsonContext.Default.RecordFrameBundleManifest);
        var manifestBytes = Encoding.UTF8.GetBytes(manifestJson);
        if (_imageBytes + indexBytes + manifestBytes.Length > _maximumBundleBytes)
        {
            throw new InvalidOperationException(
                "Frame artifact manifest exceeded its reserved space within the bundle byte limit.");
        }
        await using (var manifestStream = new FileStream(
            manifestPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 4_096,
            useAsync: true))
        {
            await manifestStream.WriteAsync(
                manifestBytes,
                _lifetimeCts.Token).ConfigureAwait(false);
        }

        var publicationDirectory = completion.PublicationDirectory ?? _configuration.FinalDirectory;
        if (Path.Exists(publicationDirectory))
        {
            throw new IOException($"Frame artifact directory appeared before publication: {publicationDirectory}");
        }

        var totalBytes = Directory.EnumerateFiles(
            _stagingDirectory,
            "*",
            SearchOption.AllDirectories).Sum(path => new FileInfo(path).Length);

        var result = new RecordFrameArtifactResult
        {
            Directory = publicationDirectory,
            Manifest = Path.Join(publicationDirectory, "manifest.json"),
            Index = Path.Join(publicationDirectory, "frames.ndjson"),
            Samples = SampleCount,
            Images = ImageCount,
            RepeatedSamples = SampleCount - ImageCount,
            TotalBytes = totalBytes,
            Truncated = IsTruncated,
            ByteLimit = _maximumBundleBytes,
        };

        Directory.Move(_stagingDirectory, publicationDirectory);
        _published = true;
        return result;
    }

    public async Task AbortAsync()
    {
        if (_published || _aborted)
        {
            return;
        }

        _aborted = true;
        _lifetimeCts.Cancel();
        _channel.Writer.TryComplete();
        try
        {
            try
            {
                await _worker.ConfigureAwait(false);
            }
            catch (OperationCanceledException ex)
            {
                _configuration.Logger.LogDebug(ex, "Frame artifact worker stopped during cleanup");
            }
        }
        finally
        {
            try
            {
                try
                {
                    await DisposeIndexWriterAsync().ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException
                    and not OutOfMemoryException
                    and not StackOverflowException
                    and not AccessViolationException)
                {
                    _configuration.Logger.LogDebug(ex, "Could not close the frame artifact index during cleanup");
                }
            }
            finally
            {
                try
                {
                    DeleteStagingDirectory();
                }
                finally
                {
                    _lifetimeCts.Dispose();
                }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!_published && !_aborted)
        {
            await AbortAsync().ConfigureAwait(false);
            return;
        }

        if (_published)
        {
            _lifetimeCts.Dispose();
        }
    }

    private async Task ProcessFramesAsync()
    {
        byte[]? previousPixels = null;
        var previousWindowOnly = false;
        var currentImageIndex = -1;
        var currentFile = "";

        try
        {
            await foreach (var queued in _channel.Reader.ReadAllAsync(_lifetimeCts.Token).ConfigureAwait(false))
            {
                if (IsTruncated)
                {
                    continue;
                }

                var windowOnly = queued.Sample.WindowOnly;
                var changed = previousPixels is null || windowOnly != previousWindowOnly ||
                    !queued.Pixels.AsSpan().SequenceEqual(previousPixels);
                byte[]? jpeg = null;
                var nextImageIndex = currentImageIndex;
                var nextFile = currentFile;
                if (changed)
                {
                    nextImageIndex++;
                    var fileName = $"frame-{nextImageIndex:D6}-t{queued.Sample.ElapsedMs:D12}.jpg";
                    nextFile = $"frames/{fileName}";
                    var (width, height) = ImageSize(windowOnly);
                    jpeg = s_encodeJpeg(queued.Pixels, width, height);
                }

                var entry = new RecordFrameIndexEntry
                {
                    SampleIndex = queued.Sample.SampleIndex,
                    ElapsedMs = queued.Sample.ElapsedMs,
                    MediaTimeMs = queued.Sample.MediaTimeMs,
                    ImageIndex = nextImageIndex,
                    File = nextFile,
                    Changed = changed,
                    Cursor = queued.Sample.Cursor,
                    Clicks = queued.Sample.Clicks,
                };
                var line = JsonSerializer.Serialize(
                    entry,
                    RecordFrameIndexJsonContext.Default.RecordFrameIndexEntry);
                var lineBytes = Encoding.UTF8.GetByteCount(line) + 1;
                if (_imageBytes + _indexBytes + (jpeg?.Length ?? 0) + lineBytes > _dataByteLimit)
                {
                    Interlocked.Exchange(ref _truncated, 1);
                    continue;
                }

                if (jpeg is not null)
                {
                    var absolutePath = Path.Join(_stagingDirectory, nextFile.Replace('/', Path.DirectorySeparatorChar));
                    await using (var imageStream = new FileStream(
                        absolutePath,
                        FileMode.CreateNew,
                        FileAccess.Write,
                        FileShare.None,
                        bufferSize: 64 * 1024,
                        useAsync: true))
                    {
                        await imageStream.WriteAsync(
                            jpeg,
                            _lifetimeCts.Token).ConfigureAwait(false);
                    }

                    currentImageIndex = nextImageIndex;
                    currentFile = nextFile;
                    Interlocked.Add(ref _imageBytes, jpeg.Length);
                    Interlocked.Increment(ref _imageCount);
                    previousPixels = queued.Pixels;
                    previousWindowOnly = windowOnly;
                    if (windowOnly)
                    {
                        _windowOnlyFiles.Add(Path.GetFileName(nextFile));
                    }
                }

                await _indexWriter.WriteLineAsync(
                    line.AsMemory(),
                    _lifetimeCts.Token).ConfigureAwait(false);
                _indexBytes += lineBytes;
                Interlocked.Exchange(ref _lastIndexedElapsedMs, queued.Sample.ElapsedMs);
                Interlocked.Increment(ref _sampleCount);
            }

            await _indexWriter.FlushAsync(_lifetimeCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _channel.Writer.TryComplete(ex);
            throw;
        }
    }

    /// <summary>
    /// Cuts every image down to the trimmed video's area and moves the pointer and click positions in the
    /// index to match, so the bundle keeps describing exactly what the MP4 shows. Window-only images are put
    /// back into a padded frame first, unless the trim is to the window alone, which they already show.
    /// Those images grow, so if the bundle no longer fits its byte limit, it keeps the images that fit, in
    /// order, and is marked truncated, as when the limit is reached while recording.
    /// </summary>
    private async Task TrimBundleAsync(RecordTrimPlan trim)
    {
        var entries = new List<(RecordFrameIndexEntry Entry, string Line, int Bytes)>();
        foreach (var line in await File.ReadAllLinesAsync(_indexPath, _lifetimeCts.Token).ConfigureAwait(false))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }
            var entry = JsonSerializer.Deserialize(line, RecordFrameIndexJsonContext.Default.RecordFrameIndexEntry)
                ?? throw new IOException("The frame index has an empty entry.");
            var cursor = entry.Cursor;
            if (cursor is not null)
            {
                var (x, y, inside) = trim.MapPoint(cursor.X, cursor.Y);
                cursor = new RecordFrameCursor { X = x, Y = y, Visible = cursor.Visible, InFrame = cursor.InFrame && inside };
            }
            var clicks = entry.Clicks?.Select(click =>
            {
                var (x, y, _) = trim.MapPoint(click.X, click.Y);
                return new RecordFrameClick { Button = click.Button, Kind = click.Kind, ElapsedMs = click.ElapsedMs, X = x, Y = y };
            }).ToArray();
            var mapped = new RecordFrameIndexEntry
            {
                SampleIndex = entry.SampleIndex,
                ElapsedMs = entry.ElapsedMs,
                MediaTimeMs = entry.MediaTimeMs,
                ImageIndex = entry.ImageIndex,
                File = entry.File,
                Changed = entry.Changed,
                Cursor = cursor,
                Clicks = clicks,
            };
            var mappedLine = JsonSerializer.Serialize(mapped, RecordFrameIndexJsonContext.Default.RecordFrameIndexEntry);
            entries.Add((mapped, mappedLine, Encoding.UTF8.GetByteCount(mappedLine) + 1));
        }

        // Image file names start with their zero-padded image index, so name order is recording order.
        var images = Directory.GetFiles(_framesDirectory, "*.jpg").Order(StringComparer.Ordinal).ToArray();
        long imageBytes = 0;
        long indexBytes = 0;
        var indexedEntries = 0;
        var keptImages = 0;
        for (; keptImages < images.Length; keptImages++)
        {
            var path = images[keptImages];
            var jpeg = TrimImage(path, trim);
            var size = jpeg?.Length ?? new FileInfo(path).Length;
            // Entries are in recording order, so the ones shown by this image directly follow those already counted.
            var nextIndexBytes = indexBytes;
            var nextIndexedEntries = indexedEntries;
            while (nextIndexedEntries < entries.Count && entries[nextIndexedEntries].Entry.ImageIndex <= keptImages)
            {
                nextIndexBytes += entries[nextIndexedEntries++].Bytes;
            }
            if (imageBytes + size + nextIndexBytes > _dataByteLimit)
            {
                break;
            }
            if (jpeg is not null)
            {
                await File.WriteAllBytesAsync(path, jpeg, _lifetimeCts.Token).ConfigureAwait(false);
            }
            imageBytes += size;
            (indexBytes, indexedEntries) = (nextIndexBytes, nextIndexedEntries);
        }
        if (keptImages < images.Length)
        {
            foreach (var path in images.Skip(keptImages))
            {
                File.Delete(path);
            }
            entries.RemoveRange(indexedEntries, entries.Count - indexedEntries);
            Interlocked.Exchange(ref _truncated, 1);
            Interlocked.Exchange(ref _imageCount, keptImages);
            Interlocked.Exchange(ref _sampleCount, entries.Count);
            Interlocked.Exchange(ref _lastIndexedElapsedMs, entries.Count > 0 ? entries[^1].Entry.ElapsedMs : 0);
        }
        Interlocked.Exchange(ref _imageBytes, imageBytes);
        await File.WriteAllTextAsync(_indexPath, string.Concat(entries.Select(e => e.Line + "\n")),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), _lifetimeCts.Token).ConfigureAwait(false);
    }

    /// <summary>The image re-saved for <paramref name="trim"/>, or <see langword="null"/> when it already matches.</summary>
    private byte[]? TrimImage(string path, RecordTrimPlan trim)
    {
        var windowOnly = _windowOnlyFiles.Contains(Path.GetFileName(path));
        if (windowOnly && ReferenceEquals(trim, _configuration.WindowCrop))
        {
            return null;
        }
        var (width, height) = ImageSize(windowOnly);
        byte[] pixels;
        // Decode from a .NET stream: Skia's own file API doesn't handle long paths.
        using (var file = File.OpenRead(path))
        using (var decoded = SKBitmap.Decode(file) ?? throw new IOException($"Could not read frame image {path}."))
        using (var bgra = decoded.Copy(SKColorType.Bgra8888) ?? throw new IOException($"Could not convert frame image {path}."))
        {
            if (bgra.Width != width || bgra.Height != height)
            {
                throw new IOException($"Frame image {path} is {bgra.Width}x{bgra.Height}, not {width}x{height}.");
            }
            pixels = bgra.Bytes;
        }
        if (windowOnly)
        {
            pixels = _configuration.WindowCrop!.ToSource(pixels, _configuration.Background);
        }
        return s_encodeJpeg(trim.Apply(pixels), trim.OutputWidth, trim.OutputHeight);
    }

    private (int Width, int Height) ImageSize(bool windowOnly)
        => windowOnly
            ? (_configuration.WindowCrop?.OutputWidth ?? throw new ArgumentException("This bundle has no window-only images."),
                _configuration.WindowCrop.OutputHeight)
            : (_configuration.Width, _configuration.Height);

    private static byte[] EncodeJpeg(byte[] bgra, int width, int height)
    {
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var bitmap = new SKBitmap(info);
        Marshal.Copy(bgra, 0, bitmap.GetPixels(), bgra.Length);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, JpegQuality)
            ?? throw new IOException("SkiaSharp could not encode the frame as JPEG.");
        return data.ToArray();
    }

    private async ValueTask DisposeIndexWriterAsync()
    {
        if (_indexDisposed)
        {
            return;
        }

        _indexDisposed = true;
        await _indexWriter.DisposeAsync().ConfigureAwait(false);
    }

    private void DeleteStagingDirectory()
    {
        if (!Directory.Exists(_stagingDirectory))
        {
            return;
        }

        try
        {
            Directory.Delete(_stagingDirectory, recursive: true);
        }
        catch (IOException ex)
        {
            _configuration.Logger.LogWarning(
                ex,
                "Could not remove incomplete frame artifact staging directory {StagingDirectory}",
                _stagingDirectory);
        }
        catch (UnauthorizedAccessException ex)
        {
            _configuration.Logger.LogWarning(
                ex,
                "Could not remove incomplete frame artifact staging directory {StagingDirectory}",
                _stagingDirectory);
        }
    }

    private sealed record QueuedFrame(byte[] Pixels, RecordFrameSample Sample);
}

[JsonSerializable(typeof(RecordFrameIndexEntry))]
[JsonSourceGenerationOptions(
    WriteIndented = false,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
internal partial class RecordFrameIndexJsonContext : JsonSerializerContext;
