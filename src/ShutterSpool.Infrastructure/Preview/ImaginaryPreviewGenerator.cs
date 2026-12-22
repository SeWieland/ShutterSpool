using MetadataExtractor;
using MetadataExtractor.Formats.Jpeg;
using MetadataExtractor.Formats.Exif;
using ShutterSpool.Application.Captures;
using ShutterSpool.Application.Preview;
using ShutterSpool.Application.Spool;
using ShutterSpool.Infrastructure.Media;
using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;

namespace ShutterSpool.Infrastructure.Preview;

internal sealed class PreviewGenerationGate(PreviewSettings settings) : IDisposable
{
    // ponytail: this bounds one Server replica; add cross-replica coordination only if shared Imaginary load requires it.
    private readonly SemaphoreSlim _slots = new(settings.MaxConcurrentGenerations);
    public Task<bool> WaitAsync(TimeSpan timeout, CancellationToken cancellationToken) => _slots.WaitAsync(timeout, cancellationToken);
    public void Release() => _slots.Release();
    public void Dispose() => _slots.Dispose();
}

internal sealed partial class ImaginaryPreviewGenerator(ICommittedOriginalReader originals, HttpClient imaginary,
    PreviewSettings settings, PreviewGenerationGate generationGate,
    ShutterSpool.Application.Workspaces.WorkspaceContext? workspace = null,
    ShutterSpool.Application.Retention.ISpoolQuotaStore? quota = null,
    PreviewAssetUseGate? useGate = null) : IPreviewGenerator, IDownloadJpegGenerator, IFocusCropGenerator
{
    private const long MaximumInputBytes = 64L * 1024 * 1024;
    private const int MaximumWebPOutputBytes = 4 * 1024 * 1024;
    private const int MaximumJpegOutputBytes = 32 * 1024 * 1024;

    public Task<byte[]> GenerateAsync(PreviewSource source, PreviewSize size, CancellationToken cancellationToken) =>
        GenerateAsync(source, size, null, cancellationToken);

    public Task<byte[]> GenerateAsync(PreviewSource source, PreviewSize size, IOriginalAssetLockLease? sharedLease,
        CancellationToken cancellationToken) => TransformAsync(source, sharedLease,
            (jpeg, original, display, token) => RequestWebPAsync(jpeg, original, display, size, token), cancellationToken);

    public async Task<IPreviewGeneration> ReserveAsync(CancellationToken cancellationToken)
    {
        if (!await generationGate.WaitAsync(TimeSpan.FromSeconds(settings.GenerationQueueTimeoutSeconds), cancellationToken))
            throw new TimeoutException("Preview generation is busy.");
        return new ReservedGeneration(this, generationGate);
    }

    public async Task<DownloadFile> GenerateAsync(Func<CancellationToken, Task<DownloadFile>> openOriginal,
        int maximumDimension, CancellationToken token)
    {
        if (maximumDimension is not (2048 or 4096)) throw new ArgumentOutOfRangeException(nameof(maximumDimension));
        if (!await generationGate.WaitAsync(TimeSpan.FromSeconds(settings.GenerationQueueTimeoutSeconds), token))
            throw new DownloadBusyException();
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(settings.GenerationTimeoutSeconds));
            DownloadFile file = await openOriginal(deadline.Token);
            await using var original = new CommittedOriginal(file.Content);
            if (file.Length > MaximumInputBytes) throw new DownloadSizeException();
            if (file.Length <= 0) throw new InvalidDataException("Empty JPEG source.");
            await using var seekable = await SeekableMediaStream.OpenAsync(original.Stream, file.Length, MaximumInputBytes, workspace, quota, deadline.Token);
            if (!ReferenceEquals(seekable.Stream, original.Stream)) await original.ReleaseAsync();
            PreviewSize display = ValidateJpegDimensions(seekable.Stream, orient: true);
            (string axis, int longSide) = ThumbnailEdge(display, new PreviewSize(maximumDimension, maximumDimension));
            using var request = new HttpRequestMessage(HttpMethod.Post,
                $"thumbnail?{axis}={longSide}&type=jpeg&stripmeta=true&quality=90&nocrop=true");
            request.Content = new OriginalUpload(seekable.Stream, original);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            using var response = await imaginary.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (response.StatusCode == HttpStatusCode.TooManyRequests) throw new DownloadBusyException();
            if (response.StatusCode == HttpStatusCode.RequestEntityTooLarge) throw new DownloadSizeException();
            if (response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout) throw new TimeoutException();
            var buffer = await ReadOutputAsync(response, MaximumJpegOutputBytes, deadline.Token);
            ValidateOutput(buffer, display, longSide);
            return new(file.Source, buffer, buffer.Length);
        }
        catch (MediaSizeLimitException) { throw new DownloadSizeException(); }
        finally { generationGate.Release(); }
    }

    private async Task<T> TransformAsync<T>(PreviewSource source, IOriginalAssetLockLease? sharedLease,
        Func<Stream, CommittedOriginal, PreviewSize, CancellationToken, Task<T>> transform, CancellationToken cancellationToken)
    {
        using IPreviewGeneration reservation = await ReserveAsync(cancellationToken);
        return await TransformReservedAsync(source, sharedLease, transform, cancellationToken);
    }

    private async Task<T> TransformReservedAsync<T>(PreviewSource source, IOriginalAssetLockLease? sharedLease,
        Func<Stream, CommittedOriginal, PreviewSize, CancellationToken, Task<T>> transform, CancellationToken cancellationToken)
    {
        if (source.Size is <= 0 or > MaximumInputBytes) throw new PreviewPermanentException("Preview source exceeds its input limit.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(settings.GenerationTimeoutSeconds));
        await using var original = new CommittedOriginal(sharedLease is null
            ? await originals.OpenReadAsync(source.AssetId, source.SpoolKey, deadline.Token)
            : await originals.OpenReadAsync(source.AssetId, source.SpoolKey, sharedLease, deadline.Token));
        SeekableMedia seekable;
        try { seekable = await SeekableMediaStream.OpenAsync(original.Stream, source.Size, MaximumInputBytes, workspace, quota, deadline.Token); }
        catch (Exception error) when (error is MediaUnreadableException or MediaSizeLimitException or MediaSizeMismatchException or InvalidDataException or EndOfStreamException)
        {
            throw new PreviewPermanentException("Preview source size does not match its committed metadata.", error);
        }
        await using (seekable)
        {
            if (!ReferenceEquals(seekable.Stream, original.Stream)) await original.ReleaseAsync();
            PreviewSize display;
            try { display = ValidateJpegDimensions(seekable.Stream, orient: true); }
            catch (Exception error) when (error is InvalidDataException or MediaSizeLimitException)
            {
                throw new PreviewPermanentException("Invalid or oversized JPEG preview source.", error);
            }
            return await transform(seekable.Stream, original, display, deadline.Token);
        }
    }

    private sealed class ReservedGeneration(ImaginaryPreviewGenerator generator, PreviewGenerationGate generationGate) : IPreviewGeneration
    {
        private PreviewGenerationGate? _gate = generationGate;

        public async Task<byte[]> GenerateAsync(PreviewSource source, PreviewSize size, IOriginalAssetLockLease? sharedLease,
            CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_gate is null, this);
            try
            {
                return await generator.TransformReservedAsync(source, sharedLease,
                    (jpeg, original, display, token) => generator.RequestWebPAsync(jpeg, original, display, size, token), cancellationToken);
            }
            finally { Dispose(); }
        }

        public void Dispose() => Interlocked.Exchange(ref _gate, null)?.Release();
    }

    private async Task<byte[]> RequestWebPAsync(Stream jpeg, CommittedOriginal original, PreviewSize display, PreviewSize size,
        CancellationToken cancellationToken)
    {
        (string axis, int length) = ThumbnailEdge(display, size);
        using MemoryStream buffer = await RequestPreviewAsync(jpeg, original, $"thumbnail?{axis}={length}&type=webp&stripmeta=true&nocrop=true",
            MaximumWebPOutputBytes, cancellationToken);
        byte[] bytes = buffer.ToArray();
        if (!PreviewMediaValidation.IsWebP(bytes, size)) throw new InvalidDataException("Preview generator returned invalid WebP.");
        return bytes;
    }

    // Imaginary /fit embeds rotated pixels in the pre-rotation canvas. Use only the tighter displayed edge.
    private static (string Axis, int Length) ThumbnailEdge(PreviewSize display, PreviewSize bounds) =>
        (long)bounds.Width * display.Height <= (long)bounds.Height * display.Width
            ? ("width", Math.Min(bounds.Width, display.Width))
            : ("height", Math.Min(bounds.Height, display.Height));

    private async Task<MemoryStream> RequestPreviewAsync(Stream jpeg, CommittedOriginal original, string operation, int maximumBytes,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, operation);
        request.Content = new OriginalUpload(jpeg, original);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        using HttpResponseMessage response = await imaginary.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        try { return await ReadOutputAsync(response, maximumBytes, cancellationToken); }
        catch (MediaSizeLimitException error) { throw new PreviewPermanentException("Preview output exceeds its limit.", error); }
    }

    private static void ValidateOutput(MemoryStream output, PreviewSize display, int longSide)
    {
        var bytes = output.GetBuffer().AsSpan(0, (int)output.Length);
        if (!IsStrippedJpeg(bytes)) throw new InvalidDataException("Incomplete or unstripped generated JPEG.");
        PreviewSize actual = ValidateJpegDimensions(output);
        int sourceLongSide = Math.Max(display.Width, display.Height);
        double scale = (double)longSide / sourceLongSide;
        int roundingTolerance = longSide == sourceLongSide ? 0 : 1;
        if (Math.Max(actual.Width, actual.Height) != longSide || actual.Width > display.Width || actual.Height > display.Height
            || Math.Abs(actual.Width - display.Width * scale) > roundingTolerance
            || Math.Abs(actual.Height - display.Height * scale) > roundingTolerance)
            throw new InvalidDataException("Unexpected generated JPEG dimensions.");
    }

    // The pinned encoder emits a single scan. Reject private APP/comment segments and data after its end marker.
    private static bool IsStrippedJpeg(ReadOnlySpan<byte> bytes)
    {
        if (!bytes.StartsWith((ReadOnlySpan<byte>)[0xff, 0xd8]) || !bytes.EndsWith((ReadOnlySpan<byte>)[0xff, 0xd9]))
            return false;
        ReadOnlySpan<byte> segments = bytes[2..^2];
        while (segments.Length >= 4 && segments[0] == 0xff)
        {
            byte marker = segments[1];
            int length = BinaryPrimitives.ReadUInt16BigEndian(segments[2..]);
            if (length < 2 || length > segments.Length - 2) return false;
            if (!IsAllowedJpegSegment(marker, segments.Slice(4, length - 2))) return false;
            segments = segments[(length + 2)..];
            if (marker == 0xda) return IsSingleJpegScan(segments);
        }
        return false;
    }

    private static bool IsAllowedJpegSegment(byte marker, ReadOnlySpan<byte> payload) => marker switch
    {
        0xe0 => payload.Length == 14 && payload.StartsWith("JFIF\0"u8) && payload[12] == 0 && payload[13] == 0,
        >= 0xe1 and <= 0xef or 0xfe => false,
        _ => true,
    };

    private static bool IsSingleJpegScan(ReadOnlySpan<byte> scan)
    {
        if (scan.IsEmpty) return false;
        int prefix;
        while ((prefix = scan.IndexOf((byte)0xff)) >= 0)
        {
            if (prefix + 1 >= scan.Length || scan[prefix + 1] is not (0 or >= 0xd0 and <= 0xd7)) return false;
            scan = scan[(prefix + 2)..];
        }
        return true;
    }

    private sealed class CommittedOriginal(Stream stream) : IAsyncDisposable
    {
        private Stream? _stream = stream;
        public Stream Stream => _stream ?? throw new ObjectDisposedException(nameof(CommittedOriginal));

        public ValueTask ReleaseAsync() => Interlocked.Exchange(ref _stream, null)?.DisposeAsync() ?? ValueTask.CompletedTask;
        ValueTask IAsyncDisposable.DisposeAsync() => ReleaseAsync();
    }

    private sealed class OriginalUpload(Stream input, CommittedOriginal original)
        : StreamContent(new BoundedReadStream(input, MaximumInputBytes), 64 * 1024)
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            try { await base.SerializeToStreamAsync(stream, context, cancellationToken); }
            finally { await original.ReleaseAsync(); }
        }
    }

    private static async Task<MemoryStream> ReadOutputAsync(HttpResponseMessage response, int maximumBytes, CancellationToken token)
    {
        if ((int)response.StatusCode >= 500 || response.StatusCode is System.Net.HttpStatusCode.TooManyRequests or System.Net.HttpStatusCode.RequestTimeout)
            throw new HttpRequestException("Image service is temporarily unavailable.");
        if (!response.IsSuccessStatusCode) throw new PreviewPermanentException("Image service rejected the source.");
        long? length = response.Content.Headers.ContentLength;
        if (length > maximumBytes) throw new MediaSizeLimitException();
        await using Stream output = await response.Content.ReadAsStreamAsync(token);
        var buffer = new MemoryStream((int)(length ?? 0));
        byte[] chunk = new byte[64 * 1024];
        int count;
        while ((count = await output.ReadAsync(chunk, token)) != 0)
        {
            if (buffer.Length > maximumBytes - count) throw new MediaSizeLimitException();
            buffer.Write(chunk, 0, count);
        }
        if (length.HasValue && length != buffer.Length) throw new EndOfStreamException("Image service response was incomplete.");
        buffer.Position = 0;
        return buffer;
    }

    private static PreviewSize ValidateJpegDimensions(Stream jpeg, bool orient = false)
    {
        // Imaginary has no decoded-resolution limit. Read only bounded headers before sending any bytes.
        jpeg.Position = 0;
        try
        {
            using var headers = new BoundedReadStream(jpeg, 1024 * 1024);
            var metadata = JpegMetadataReader.ReadMetadata(headers, orient ? [new JpegReader(), new ExifReader()] : [new JpegReader()]);
            JpegDirectory? dimensions = metadata.OfType<JpegDirectory>().FirstOrDefault();
            if (dimensions is null
                || !dimensions.TryGetInt32(JpegDirectory.TagDataPrecision, out int precision) || precision != 8
                || !dimensions.TryGetInt32(JpegDirectory.TagImageWidth, out int width) || width <= 0
                || !dimensions.TryGetInt32(JpegDirectory.TagImageHeight, out int height) || height <= 0)
                throw new InvalidDataException("Invalid JPEG dimensions.");
            if ((long)width * height > 60_000_000) throw new MediaSizeLimitException();
            return metadata.OfType<ExifIfd0Directory>().FirstOrDefault() is { } exif
                && exif.TryGetInt32(ExifDirectoryBase.TagOrientation, out int rotation) && rotation is >= 5 and <= 8
                ? new(height, width) : new(width, height);
        }
        catch (Exception error) when (error is ImageProcessingException or IOException)
        {
            throw new InvalidDataException("Invalid JPEG source.", error);
        }
        finally { jpeg.Position = 0; }
    }

    private sealed class BoundedReadStream(Stream inner, long maximum) : Stream
    {
        private readonly long _maximum = maximum;
        private long _remaining = maximum;
        public override bool CanRead => true;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => Math.Min(inner.Length, _maximum);
        public override long Position { get => _maximum - _remaining; set => Seek(value, SeekOrigin.Begin); }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = inner.Read(buffer, offset, (int)Math.Min(count, _remaining + 1));
            _remaining -= read;
            if (_remaining < 0) throw new PreviewPermanentException("Preview source exceeds its input limit.");
            return read;
        }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int read = await inner.ReadAsync(buffer[..(int)Math.Min(buffer.Length, _remaining + 1)], cancellationToken);
            _remaining -= read;
            if (_remaining < 0) throw new PreviewPermanentException("Preview source exceeds its input limit.");
            return read;
        }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin)
        {
            long target = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => Position + offset,
                SeekOrigin.End => Length + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin)),
            };
            if (target < 0 || target > Length) throw new IOException("Seek exceeded the preview input limit.");
            long position = inner.Seek(target, SeekOrigin.Begin);
            _remaining = _maximum - position;
            return position;
        }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
