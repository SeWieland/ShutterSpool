using ShutterSpool.Application.Preview;
using System.Buffers.Binary;
using System.IO.Hashing;

namespace ShutterSpool.Infrastructure.Preview;

internal sealed partial class ImaginaryPreviewGenerator
{
    public async Task<FocusCrop> GenerateFocusAsync(PreviewSource source, int x, int y, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(x);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(x, 10000);
        ArgumentOutOfRangeException.ThrowIfNegative(y);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(y, 10000);
        using IDisposable? slot = useGate is null ? null : await useGate.EnterGenerationAsync(
            TimeSpan.FromSeconds(settings.GenerationQueueTimeoutSeconds), cancellationToken);
        using IPreviewGeneration generation = await ReserveAsync(cancellationToken);
        using IDisposable? use = useGate?.TryEnter(source.AssetId);
        if (useGate is not null && use is null) throw new FileNotFoundException("The focus source is unavailable.");
        return await TransformReservedAsync(source, null, ExtractAsync, cancellationToken);

        async Task<FocusCrop> ExtractAsync(Stream jpeg, CommittedOriginal original, PreviewSize display, CancellationToken token)
        {
            int side = Math.Min(1024, Math.Min(display.Width, display.Height));
            int left = Origin(x, display.Width, side);
            int top = Origin(y, display.Height, side);
            string operation = $"extract?left={left}&top={top}&areawidth={side}&areaheight={side}&type=png&stripmeta=true";
            using var png = await RequestPreviewAsync(jpeg, original, operation, 5 * 1024 * 1024, token);
            return new(ReadCropPng(png, side), display, left, top);
        }
    }

    private static int Origin(int center, int length, int side) =>
        Math.Clamp((int)((long)center * length / 10000) - side / 2, 0, length - side);

    // Retain only the pinned encoder's pixel chunks. Its optional pHYs can carry source print density.
    private static byte[] ReadCropPng(MemoryStream output, int side)
    {
        Span<byte> bytes = output.GetBuffer().AsSpan(0, (int)output.Length);
        if (!bytes.StartsWith((ReadOnlySpan<byte>)[137, 80, 78, 71, 13, 10, 26, 10]))
            throw new InvalidDataException("Invalid focus PNG signature.");
        ReadOnlySpan<byte> header = ReadPngChunk(bytes[8..]);
        if (!IsCropPngHeader(header, side))
            throw new InvalidDataException("Unexpected focus PNG dimensions, metadata or content.");

        int read = 8 + header.Length, written = read;
        bool pixels = false;
        while (ReadPngChunk(bytes[read..]) is { IsEmpty: false } chunk)
        {
            var type = chunk.Slice(4, 4);
            var data = chunk[8..^4];
            read += chunk.Length;
            if (type.SequenceEqual("pHYs"u8) && data.Length == 9 && !pixels)
            {
                continue;
            }
            if (type.SequenceEqual("IDAT"u8)) pixels |= !data.IsEmpty;
            else if (type.SequenceEqual("IEND"u8) && data.IsEmpty && pixels && read == bytes.Length)
            {
                chunk.CopyTo(bytes[written..]);
                return bytes[..(written + chunk.Length)].ToArray();
            }
            else break;
            chunk.CopyTo(bytes[written..]);
            written += chunk.Length;
        }
        throw new InvalidDataException("Unexpected focus PNG dimensions, metadata or content.");
    }

    private static bool IsCropPngHeader(ReadOnlySpan<byte> chunk, int side)
    {
        if (chunk.IsEmpty) return false;
        var data = chunk[8..^4];
        return chunk.Slice(4, 4).SequenceEqual("IHDR"u8) && data.Length == 13
            && BinaryPrimitives.ReadUInt32BigEndian(data) == side && BinaryPrimitives.ReadUInt32BigEndian(data[4..]) == side
            && data[8] == 8 && data[9] is (0 or 2 or 4 or 6) && data[10..].SequenceEqual((ReadOnlySpan<byte>)[0, 0, 0]);
    }

    private static ReadOnlySpan<byte> ReadPngChunk(ReadOnlySpan<byte> remaining)
    {
        if (remaining.Length < 12) return [];
        uint size = BinaryPrimitives.ReadUInt32BigEndian(remaining);
        if (size > remaining.Length - 12) return [];
        var chunk = remaining[..((int)size + 12)];
        return BinaryPrimitives.ReadUInt32BigEndian(chunk[^4..]) == Crc32.HashToUInt32(chunk[4..^4]) ? chunk : [];
    }
}
