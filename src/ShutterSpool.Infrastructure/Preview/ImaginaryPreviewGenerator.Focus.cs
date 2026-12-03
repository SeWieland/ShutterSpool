using ShutterSpool.Application.Preview;
using System.Buffers.Binary;
using System.IO.Hashing;

namespace ShutterSpool.Infrastructure.Preview;

internal sealed partial class ImaginaryPreviewGenerator
{
    public Task<FocusCrop> GenerateFocusAsync(PreviewSource source, int x, int y, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(x);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(x, 10000);
        ArgumentOutOfRangeException.ThrowIfNegative(y);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(y, 10000);
        return TransformAsync(source, null, true, ExtractAsync, cancellationToken);

        async Task<FocusCrop> ExtractAsync(Stream jpeg, PreviewSize display, CancellationToken token)
        {
            int side = Math.Min(1024, Math.Min(display.Width, display.Height));
            int left = Origin(x, display.Width, side);
            int top = Origin(y, display.Height, side);
            string operation = $"extract?left={left}&top={top}&areawidth={side}&areaheight={side}&type=png&stripmeta=true";
            using var png = await RequestPreviewAsync(jpeg, operation, 5 * 1024 * 1024, token);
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
        int read = 8, written = 8;
        bool pixels = false;
        while (bytes.Length - read >= 12)
        {
            var chunk = bytes[read..];
            uint size = BinaryPrimitives.ReadUInt32BigEndian(chunk);
            if (size > chunk.Length - 12) break;
            int length = (int)size;
            var type = chunk.Slice(4, 4);
            var data = chunk.Slice(8, length);
            if (BinaryPrimitives.ReadUInt32BigEndian(chunk[(8 + length)..]) != Crc32.HashToUInt32(chunk.Slice(4, length + 4)))
                break;
            if (read == 8)
            {
                if (!type.SequenceEqual("IHDR"u8) || length != 13
                    || BinaryPrimitives.ReadUInt32BigEndian(data) != side || BinaryPrimitives.ReadUInt32BigEndian(data[4..]) != side
                    || data[8] != 8 || data[9] is not (0 or 2 or 4 or 6) || !data[10..].SequenceEqual((ReadOnlySpan<byte>)[0, 0, 0])) break;
            }
            else if (type.SequenceEqual("pHYs"u8) && length == 9 && !pixels)
            {
                read += length + 12;
                continue;
            }
            else if (type.SequenceEqual("IDAT"u8)) pixels |= length > 0;
            else if (type.SequenceEqual("IEND"u8) && length == 0 && pixels && chunk.Length == 12)
            {
                chunk.CopyTo(bytes[written..]);
                return bytes[..(written + 12)].ToArray();
            }
            else break;
            chunk[..(length + 12)].CopyTo(bytes[written..]);
            read += length + 12;
            written += length + 12;
        }
        throw new InvalidDataException("Unexpected focus PNG dimensions, metadata or content.");
    }
}
