#if NET11_0_OR_GREATER
using System.Buffers;
#endif
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace LithoSharp.Images;

internal static partial class PngCodec
{

#if NET11_0_OR_GREATER
    private static void CompressScanlinePart(ZLibEncoder encoder, ReadOnlySpan<byte> source, Span<byte> buffer,
        MemoryStream compressed, long maxInputBytes, CancellationToken cancellationToken)
    {
        var isFinalBlock = source.IsEmpty;
        OperationStatus status;
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            status = encoder.Compress(source, buffer, out var consumed, out var written, isFinalBlock);
            if (written > maxInputBytes - compressed.Length)
                throw new ImageLimitException("Encoded PNG bytes exceed the configured limit.");
            compressed.Write(buffer[..written]);
            source = source[consumed..];
        }
        while (status == OperationStatus.DestinationTooSmall);
    }
#endif

    private static RgbaImage DecodePixels(int width, int height, int channels, int color, int outputLength,
        int stride, ReadOnlyMemory<byte> compressed, byte[]? transparent, CancellationToken cancellationToken)
    {
        ValidateZlibHeader(compressed.Span);
        var output = new byte[outputLength];
        var previous = new byte[stride];
        var current = new byte[stride];
#if NET11_0_OR_GREATER
        using var decoder = new ZLibDecoder();
        var remaining = compressed.Span;
        Span<byte> filterByte = stackalloc byte[1];
#else
        using var input = new ExactZlibInput(compressed, cancellationToken);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
#endif
        uint adlerA = 1;
        uint adlerB = 0;
        for (var y = 0; y < height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
#if NET11_0_OR_GREATER
            ReadScanline(decoder, ref remaining, filterByte);
            var filter = (int)filterByte[0];
#else
            var filter = zlib.ReadByte();
#endif
            if (filter is < 0 or > 4)
                throw Invalid(filter < 0 ? "PNG decompressed scanlines are truncated." : "PNG scanline filter is invalid.");
            AddAdler((byte)filter, ref adlerA, ref adlerB);
#if NET11_0_OR_GREATER
            ReadScanline(decoder, ref remaining, current);
#else
            ReadScanline(zlib, current, cancellationToken);
#endif
            for (var i = 0; i < stride; i++)
            {
                if ((i & 4095) == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                AddAdler(current[i], ref adlerA, ref adlerB);
                var left = i >= channels ? current[i - channels] : 0;
                var above = previous[i];
                var upperLeft = i >= channels ? previous[i - channels] : 0;
                var prediction = filter switch
                {
                    0 => 0,
                    1 => left,
                    2 => above,
                    3 => (left + above) / 2,
                    _ => Paeth(left, above, upperLeft)
                };
                current[i] = unchecked((byte)(current[i] + prediction));
            }
            for (var x = 0; x < width; x++)
            {
                if ((x & 4095) == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                var from = x * channels;
                var to = (y * width + x) * 4;
                if (color is 0 or 4)
                {
                    output[to] = output[to + 1] = output[to + 2] = current[from];
                    output[to + 3] = color == 4 ? current[from + 1]
                        : transparent is not null && current[from] == transparent[0] ? (byte)0 : (byte)255;
                }
                else
                {
                    current.AsSpan(from, 3).CopyTo(output.AsSpan(to, 3));
                    output[to + 3] = color == 6 ? current[from + 3]
                        : transparent is not null && current[from] == transparent[0]
                            && current[from + 1] == transparent[1] && current[from + 2] == transparent[2] ? (byte)0 : (byte)255;
                }
            }
            (current, previous) = (previous, current);
        }
        cancellationToken.ThrowIfCancellationRequested();
#if NET11_0_OR_GREATER
        var status = decoder.Decompress(remaining, filterByte, out var consumed, out var written);
        if (written != 0)
            throw Invalid("PNG decompressed image data exceeds the required scanline length.");
        if (status != OperationStatus.Done)
            throw Invalid("PNG zlib stream is truncated or invalid.");
        if (consumed != remaining.Length)
#else
        if (zlib.ReadByte() != -1)
            throw Invalid("PNG decompressed image data exceeds the required scanline length.");
        if (input.BytesRead != compressed.Length)
#endif
            throw Invalid("PNG IDAT contains trailing bytes or multiple zlib streams.");
        var expectedAdler = BinaryPrimitives.ReadUInt32BigEndian(compressed.Span[^4..]);
        if ((adlerB << 16 | adlerA) != expectedAdler)
            throw Invalid("PNG zlib checksum is missing or invalid.");
        return new RgbaImage(width, height, output);
    }

#if NET11_0_OR_GREATER
    private static void ReadScanline(ZLibDecoder decoder, ref ReadOnlySpan<byte> source, scoped Span<byte> destination)
    {
        var status = decoder.Decompress(source, destination, out var consumed, out var written);
        if (status == OperationStatus.InvalidData)
            throw Invalid("PNG zlib stream is invalid.");
        if (written != destination.Length)
            throw Invalid("PNG decompressed scanlines are truncated.");
        source = source[consumed..];
    }
#else
    private static void ReadScanline(Stream stream, Span<byte> destination, CancellationToken cancellationToken)
    {
        while (!destination.IsEmpty)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = stream.Read(destination);
            if (read == 0)
                throw Invalid("PNG decompressed scanlines are truncated.");
            destination = destination[read..];
        }
    }
#endif

    private static void AddAdler(byte value, ref uint a, ref uint b)
    {
        a = (a + value) % 65521;
        b = (b + a) % 65521;
    }

    private static int Paeth(int left, int above, int upperLeft)
    {
        var p = left + above - upperLeft;
        var dl = Math.Abs(p - left);
        var da = Math.Abs(p - above);
        var du = Math.Abs(p - upperLeft);
        return dl <= da && dl <= du ? left : da <= du ? above : upperLeft;
    }
}
