#if NET11_0_OR_GREATER
using System.Buffers;
#endif
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace LithoSharp.Images;

internal static partial class PngCodec
{
    public const string Profile = "png-v1;8bit;noninterlaced;gray-rgb-grayalpha-rgba;srgb-or-untagged;rgba8-output;filter0;zlib";

    private static ReadOnlySpan<byte> Signature => [137, 80, 78, 71, 13, 10, 26, 10];
    private static readonly uint[] CrcTable = CreateCrcTable();
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static RgbaImage Decode(Stream input, ImageLimits? limits = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        cancellationToken.ThrowIfCancellationRequested();
        limits ??= ImageLimits.Default;
        limits.Validate();
        using var buffer = new MemoryStream();
        var block = new byte[8192];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var allowance = Math.Min(block.Length, Math.Min(limits.MaxInputBytes, Array.MaxLength) - buffer.Length + 1);
            var read = input.Read(block, 0, (int)allowance);
            if (read == 0)
                break;
            if (buffer.Length + read > limits.MaxInputBytes || buffer.Length + read > Array.MaxLength)
                throw new ImageLimitException("PNG input bytes exceed the configured limit.");
            buffer.Write(block, 0, read);
        }
        return Decode(buffer.GetBuffer().AsSpan(0, (int)buffer.Length), limits, cancellationToken);
    }

    public static RgbaImage Decode(ReadOnlySpan<byte> input, ImageLimits? limits = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        limits ??= ImageLimits.Default;
        limits.Validate();
        if (input.Length > limits.MaxInputBytes)
            throw new ImageLimitException("PNG input bytes exceed the configured limit.");
        if (input.Length < 8 || !input[..8].SequenceEqual(Signature))
            throw Invalid("PNG signature is missing or invalid.");

        var width = 0;
        var height = 0;
        var channels = 0;
        var color = 0;
        var outputLength = 0;
        var scanlineLength = 0;
        var offset = 8;
        var chunkCount = 0;
        var sawHeader = false;
        var sawData = false;
        var endedData = false;
        var sawEnd = false;
        var paletteEntries = 0;
        byte[]? transparent = null;
        var uniqueChunks = new HashSet<string>(StringComparer.Ordinal);
        var paletteNames = new HashSet<string>(StringComparer.Ordinal);
        using var compressed = new MemoryStream();

        while (offset < input.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++chunkCount > limits.MaxChunkCount)
                throw new ImageLimitException("PNG chunk count exceeds the configured limit.");
            if (input.Length - offset < 12)
                throw Invalid("PNG chunk header or CRC is truncated.");
            var unsignedLength = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(offset, 4));
            if (unsignedLength > int.MaxValue)
                throw Invalid("PNG chunk length exceeds the PNG 31-bit limit.");
            if (unsignedLength > limits.MaxChunkBytes)
                throw new ImageLimitException("PNG chunk length exceeds the configured limit.");
            var length = (int)unsignedLength;
            if (length > input.Length - offset - 12)
                throw Invalid("PNG chunk data is truncated.");
            var type = input.Slice(offset + 4, 4);
            for (var i = 0; i < 4; i++)
                if (type[i] is not (>= (byte)'A' and <= (byte)'Z') and not (>= (byte)'a' and <= (byte)'z'))
                    throw Invalid("PNG chunk type must contain four ASCII letters.");
            if ((type[2] & 32) != 0)
                throw Invalid("PNG chunk type has an invalid reserved bit.");
            var name = Encoding.ASCII.GetString(type);
            var payload = input.Slice(offset + 8, length);
            var expectedCrc = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(offset + 8 + length, 4));
            if (ComputeCrc(input.Slice(offset + 4, length + 4), cancellationToken) != expectedCrc)
                throw Invalid($"PNG {name} CRC is invalid.");
            offset += length + 12;
            if (!sawHeader && name != "IHDR")
                throw Invalid("PNG IHDR must be the first chunk.");
            if (sawData && name != "IDAT")
                endedData = true;

            switch (name)
            {
                case "IHDR":
                    if (sawHeader || length != 13)
                        throw Invalid("PNG must have one 13-byte IHDR chunk.");
                    var imageWidth = BinaryPrimitives.ReadUInt32BigEndian(payload[..4]);
                    var imageHeight = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(4, 4));
                    if (imageWidth == 0 || imageHeight == 0 || imageWidth > int.MaxValue || imageHeight > int.MaxValue)
                        throw Invalid("PNG dimensions must be positive 31-bit integers.");
                    var depth = payload[8];
                    color = payload[9];
                    if (!(color switch
                    {
                        0 => depth is 1 or 2 or 4 or 8 or 16,
                        2 or 4 or 6 => depth is 8 or 16,
                        3 => depth is 1 or 2 or 4 or 8,
                        _ => false
                    }))
                        throw Invalid("PNG color type and bit depth are not a valid combination.");
                    if (payload[10] != 0 || payload[11] != 0 || payload[12] > 1)
                        throw Invalid("PNG compression, filter or interlace method is invalid.");
                    if (color == 3 || depth != 8 || payload[12] != 0)
                        throw Unsupported("palette, sub-8/16-bit or Adam7 images");
                    outputLength = limits.ValidateDimensions(imageWidth, imageHeight);
                    width = (int)imageWidth;
                    height = (int)imageHeight;
                    channels = color switch { 0 => 1, 2 => 3, 4 => 2, _ => 4 };
                    var scanlineBytes = checked(((long)width * channels + 1) * height);
                    if (scanlineBytes > limits.MaxDecodedBytes || scanlineBytes > Array.MaxLength)
                        throw new ImageLimitException("PNG decompressed scanline bytes exceed the configured limit.");
                    scanlineLength = checked(width * channels);
                    sawHeader = true;
                    break;

                case "PLTE":
                    Single(uniqueChunks, name);
                    BeforeData(sawData, name);
                    if (color is 0 or 4 || length is < 3 or > 768 || length % 3 != 0)
                        throw Invalid("PNG suggested PLTE must contain 1–256 RGB entries and is allowed only for RGB/RGBA input.");
                    if (transparent is not null || uniqueChunks.Contains("bKGD") || uniqueChunks.Contains("hIST"))
                        throw Invalid("PNG PLTE must precede tRNS, bKGD and hIST.");
                    paletteEntries = length / 3;
                    break;

                case "IDAT":
                    if (endedData)
                        throw Invalid("PNG IDAT chunks must be consecutive.");
                    sawData = true;
                    compressed.Write(payload);
                    break;

                case "IEND":
                    if (!sawData || length != 0)
                        throw Invalid("PNG IEND must be empty and follow IDAT.");
                    if (offset != input.Length)
                        throw Invalid("PNG has trailing data after IEND.");
                    sawEnd = true;
                    break;

                case "tRNS":
                    Single(uniqueChunks, name);
                    BeforeData(sawData, name);
                    if (color is 4 or 6 || length != (color == 0 ? 2 : 6))
                        throw Invalid("PNG tRNS length or color type is invalid; alpha images cannot contain tRNS.");
                    transparent = color == 0 ? [payload[1]] : [payload[1], payload[3], payload[5]];
                    break;

                case "sRGB":
                case "gAMA":
                case "cHRM":
                case "sBIT":
                    Single(uniqueChunks, name);
                    BeforeData(sawData || paletteEntries != 0, name);
                    ValidateColorMetadata(name, payload, channels);
                    break;

                case "acTL":
                case "fcTL":
                case "fdAT":
                    throw Unsupported("APNG animation");
                case "iCCP":
                case "cICP":
                case "mDCV":
                case "cLLI":
                    throw Unsupported($"{name} color management or HDR metadata");
                case "eXIf":
                    throw Unsupported("eXIf orientation or metadata");

                default:
                    if ((type[0] & 32) == 0)
                        throw Unsupported($"unknown critical chunk {name}");
                    ValidateAncillary(name, payload, sawData, color, paletteEntries, uniqueChunks, paletteNames);
                    break;
            }
            if (sawEnd)
                break;
        }
        if (!sawEnd)
            throw Invalid("PNG is missing IEND or image data.");
        return DecodePixels(width, height, channels, color, outputLength, scanlineLength,
            compressed.GetBuffer().AsMemory(0, (int)compressed.Length), transparent, cancellationToken);
    }

    public static byte[] Encode(RgbaImage image, CompressionLevel compressionLevel = CompressionLevel.Optimal,
        ImageLimits? limits = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        cancellationToken.ThrowIfCancellationRequested();
        limits ??= ImageLimits.Default;
        limits.ValidateDimensions(image.Width, image.Height);
        if (!Enum.IsDefined(compressionLevel))
            throw new ArgumentOutOfRangeException(nameof(compressionLevel));
        var stride = checked(image.Width * 4);
        if (((long)stride + 1) * image.Height > limits.MaxDecodedBytes)
            throw new ImageLimitException("PNG decompressed scanline bytes exceed the configured limit.");
        if (limits.MaxChunkBytes < 13 || limits.MaxChunkCount < 4)
            throw new ImageLimitException("PNG encoding requires a 13-byte IHDR and at least four chunks.");
        using var compressed = new MemoryStream();
#if NET11_0_OR_GREATER
        var quality = compressionLevel switch
        {
            CompressionLevel.Fastest => 1,
            CompressionLevel.NoCompression => 0,
            CompressionLevel.SmallestSize => 9,
            _ => -1
        };
        using (var encoder = new ZLibEncoder(quality))
        {
            Span<byte> buffer = stackalloc byte[8192];
            for (var y = 0; y < image.Height; y++)
            {
                CompressScanlinePart(encoder, [0], buffer, compressed, limits.MaxInputBytes, cancellationToken);
                CompressScanlinePart(encoder, image.Pixels.Span.Slice(y * stride, stride), buffer, compressed,
                    limits.MaxInputBytes, cancellationToken);
            }
            CompressScanlinePart(encoder, [], buffer, compressed, limits.MaxInputBytes, cancellationToken);
        }
#else
        using (var zlib = new ZLibStream(compressed, compressionLevel, leaveOpen: true))
        {
            for (var y = 0; y < image.Height; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                zlib.WriteByte(0);
                zlib.Write(image.Pixels.Span.Slice(y * stride, stride));
                if (compressed.Length > limits.MaxInputBytes)
                    throw new ImageLimitException("Encoded PNG bytes exceed the configured limit.");
            }
        }
#endif
        var chunkSize = Math.Min(64 * 1024, limits.MaxChunkBytes);
        var idatCount = (compressed.Length + chunkSize - 1) / chunkSize;
        if (idatCount + 3 > limits.MaxChunkCount)
            throw new ImageLimitException("Encoded PNG chunk count exceeds the configured limit.");
        var outputLength = checked(8 + 25 + 13 + compressed.Length + idatCount * 12 + 12);
        if (outputLength > limits.MaxInputBytes || outputLength > Array.MaxLength)
            throw new ImageLimitException("Encoded PNG bytes exceed the configured limit.");
        using var output = new MemoryStream((int)outputLength);
        output.Write(Signature);
        Span<byte> header = stackalloc byte[13];
        header.Clear();
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)image.Width);
        BinaryPrimitives.WriteUInt32BigEndian(header[4..], (uint)image.Height);
        header[8] = 8;
        header[9] = 6;
        WriteChunk(output, "IHDR"u8, header, cancellationToken);
        WriteChunk(output, "sRGB"u8, [0], cancellationToken);
        var data = compressed.GetBuffer().AsSpan(0, (int)compressed.Length);
        while (!data.IsEmpty)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = Math.Min(data.Length, chunkSize);
            WriteChunk(output, "IDAT"u8, data[..count], cancellationToken);
            data = data[count..];
        }
        WriteChunk(output, "IEND"u8, [], cancellationToken);
        return output.ToArray();
    }
}
