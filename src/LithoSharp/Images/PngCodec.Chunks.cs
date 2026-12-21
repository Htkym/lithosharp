#if NET11_0_OR_GREATER
using System.Buffers;
#endif
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace LithoSharp.Images;

internal static partial class PngCodec
{
    private static void ValidateColorMetadata(string name, ReadOnlySpan<byte> payload, int channels)
    {
        switch (name)
        {
            case "sRGB":
                if (payload.Length != 1 || payload[0] > 3)
                    throw Invalid("PNG sRGB rendering intent is invalid.");
                break;
            case "gAMA":
                if (payload.Length != 4 || BinaryPrimitives.ReadUInt32BigEndian(payload) is 0 or > int.MaxValue)
                    throw Invalid("PNG gAMA must contain one positive four-byte gamma value.");
                if (BinaryPrimitives.ReadUInt32BigEndian(payload) != 45455)
                    throw Unsupported("gAMA differing from the sRGB value 45455");
                break;
            case "cHRM":
                if (payload.Length != 32)
                    throw Invalid("PNG cHRM must contain eight four-byte chromaticity values.");
                ReadOnlySpan<uint> srgb = [31270, 32900, 64000, 33000, 30000, 60000, 15000, 6000];
                for (var i = 0; i < srgb.Length; i++)
                {
                    if (BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(i * 4, 4)) > int.MaxValue)
                        throw Invalid("PNG cHRM chromaticity is outside the PNG integer range.");
                    if (BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(i * 4, 4)) != srgb[i])
                        throw Unsupported("cHRM differing from the fixed sRGB chromaticities");
                }
                break;
            case "sBIT":
                if (payload.Length != channels || payload.Contains((byte)0))
                    throw Invalid("PNG sBIT length or significant-bit count is invalid.");
                foreach (var value in payload)
                    if (value > 8)
                        throw Invalid("PNG sBIT significant bits exceed the image bit depth.");
                break;
        }
    }

    private static void ValidateAncillary(string name, ReadOnlySpan<byte> payload, bool sawData, int color,
        int paletteEntries, HashSet<string> uniqueChunks, HashSet<string> paletteNames)
    {
        switch (name)
        {
            case "tEXt":
                var textOffset = KeywordEnd(payload) + 1;
                if (payload[textOffset..].Contains((byte)0))
                    throw Invalid("PNG tEXt text cannot contain a null byte.");
                break;
            case "zTXt":
                var compressedOffset = KeywordEnd(payload) + 1;
                if (payload.Length <= compressedOffset || payload[compressedOffset] != 0)
                    throw Invalid("PNG zTXt compression method is invalid.");
                ValidateZlibHeader(payload[(compressedOffset + 1)..]);
                break;
            case "iTXt":
                ValidateInternationalText(payload);
                break;
            case "pHYs":
                Single(uniqueChunks, name);
                BeforeData(sawData, name);
                if (payload.Length != 9 || payload[8] > 1
                    || BinaryPrimitives.ReadUInt32BigEndian(payload) > int.MaxValue
                    || BinaryPrimitives.ReadUInt32BigEndian(payload[4..]) > int.MaxValue)
                    throw Invalid("PNG pHYs length or unit is invalid.");
                break;
            case "tIME":
                Single(uniqueChunks, name);
                if (payload.Length != 7 || payload[2] is < 1 or > 12 || payload[3] is < 1 or > 31
                    || payload[4] > 23 || payload[5] > 59 || payload[6] > 60)
                    throw Invalid("PNG tIME timestamp is invalid.");
                break;
            case "bKGD":
                Single(uniqueChunks, name);
                BeforeData(sawData, name);
                if (payload.Length != (color is 0 or 4 ? 2 : 6))
                    throw Invalid("PNG bKGD length does not match the color type.");
                break;
            case "hIST":
                Single(uniqueChunks, name);
                BeforeData(sawData, name);
                if (paletteEntries == 0 || payload.Length != paletteEntries * 2)
                    throw Invalid("PNG hIST requires one frequency for every PLTE entry.");
                break;
            case "sPLT":
                BeforeData(sawData, name);
                var keywordLength = KeywordEnd(payload);
                var paletteName = Encoding.Latin1.GetString(payload[..keywordLength]);
                if (!paletteNames.Add(paletteName))
                    throw Invalid("PNG sPLT palette names must be distinct.");
                var start = keywordLength + 1;
                if (payload.Length <= start || payload[start] is not (8 or 16))
                    throw Invalid("PNG sPLT sample depth is invalid.");
                var entrySize = payload[start] == 8 ? 6 : 10;
                if ((payload.Length - start - 1) % entrySize != 0)
                    throw Invalid("PNG sPLT palette entries are truncated.");
                var lastFrequency = ushort.MaxValue;
                for (var i = start + 1; i < payload.Length; i += entrySize)
                {
                    var frequency = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(i + entrySize - 2, 2));
                    if (frequency > lastFrequency)
                        throw Invalid("PNG sPLT frequencies must be in decreasing order.");
                    lastFrequency = frequency;
                }
                break;
        }
    }

    private static int KeywordEnd(ReadOnlySpan<byte> payload)
    {
        var end = payload.IndexOf((byte)0);
        if (end is < 1 or > 79 || payload[0] == 32 || payload[end - 1] == 32)
            throw Invalid("PNG text or palette keyword must contain 1–79 valid Latin-1 bytes.");
        for (var i = 0; i < end; i++)
            if (!(payload[i] is >= 32 and <= 126 or >= 161) || (i != 0 && payload[i] == 32 && payload[i - 1] == 32))
                throw Invalid("PNG keyword contains an invalid character or consecutive spaces.");
        return end;
    }

    private static void ValidateInternationalText(ReadOnlySpan<byte> payload)
    {
        var start = KeywordEnd(payload) + 1;
        if (payload.Length - start < 4 || payload[start] > 1 || (payload[start] == 1 && payload[start + 1] != 0))
            throw Invalid("PNG iTXt compression fields are invalid.");
        var compressed = payload[start] == 1;
        start += 2;
        var languageEnd = payload[start..].IndexOf((byte)0);
        if (languageEnd < 0)
            throw Invalid("PNG iTXt language tag is unterminated.");
        var language = payload.Slice(start, languageEnd);
        var subtagLength = 0;
        var primary = true;
        foreach (var value in language)
        {
            if (value == '-')
            {
                if (subtagLength == 0)
                    throw Invalid("PNG iTXt language tag has an empty subtag.");
                subtagLength = 0;
                primary = false;
            }
            else if (value is >= (byte)'A' and <= (byte)'Z' or >= (byte)'a' and <= (byte)'z' or >= (byte)'0' and <= (byte)'9')
            {
                if (primary && value is >= (byte)'0' and <= (byte)'9')
                    throw Invalid("PNG iTXt primary language subtag must contain letters.");
                if (++subtagLength > 8)
                    throw Invalid("PNG iTXt language tag subtag is too long.");
            }
            else
                throw Invalid("PNG iTXt language tag must contain ASCII letters, digits and hyphens.");
        }
        if (!language.IsEmpty && subtagLength == 0)
            throw Invalid("PNG iTXt language tag has an empty subtag.");
        start += languageEnd + 1;
        var translatedEnd = payload[start..].IndexOf((byte)0);
        if (translatedEnd < 0)
            throw Invalid("PNG iTXt translated keyword is unterminated.");
        ValidateUtf8(payload.Slice(start, translatedEnd));
        start += translatedEnd + 1;
        if (compressed)
            ValidateZlibHeader(payload[start..]);
        else
            ValidateUtf8(payload[start..]);
    }

    private static void ValidateUtf8(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Contains((byte)0))
            throw Invalid("PNG iTXt text cannot contain a null byte.");
        try
        {
            StrictUtf8.GetCharCount(bytes);
        }
        catch (DecoderFallbackException exception)
        {
            throw new InvalidDataException("PNG iTXt text is not valid UTF-8.", exception);
        }
    }

    private static void ValidateZlibHeader(ReadOnlySpan<byte> data)
    {
        if (data.Length < 6 || (data[0] & 15) != 8 || (data[0] >> 4) > 7
            || ((data[0] << 8) + data[1]) % 31 != 0 || (data[1] & 32) != 0)
            throw Invalid("PNG zlib header is truncated or invalid, or requests a preset dictionary.");
    }

    private static void Single(HashSet<string> seen, string name)
    {
        if (!seen.Add(name))
            throw Invalid($"PNG {name} chunk must not be repeated.");
    }

    private static void BeforeData(bool sawData, string name)
    {
        if (sawData)
            throw Invalid($"PNG {name} chunk appears after its permitted position.");
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data, CancellationToken cancellationToken)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(number, (uint)data.Length);
        output.Write(number);
        output.Write(type);
        output.Write(data);
        var crc = UpdateCrc(uint.MaxValue, type, cancellationToken);
        crc = UpdateCrc(crc, data, cancellationToken);
        BinaryPrimitives.WriteUInt32BigEndian(number, ~crc);
        output.Write(number);
    }

    private static uint ComputeCrc(ReadOnlySpan<byte> data, CancellationToken cancellationToken) =>
        ~UpdateCrc(uint.MaxValue, data, cancellationToken);

    private static uint UpdateCrc(uint crc, ReadOnlySpan<byte> data, CancellationToken cancellationToken)
    {
        for (var i = 0; i < data.Length; i++)
        {
            if ((i & 65535) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            crc = CrcTable[(crc ^ data[i]) & 255] ^ (crc >> 8);
        }
        return crc;
    }

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            var value = i;
            for (var bit = 0; bit < 8; bit++)
                value = (value & 1) == 0 ? value >> 1 : 0xedb88320U ^ (value >> 1);
            table[i] = value;
        }
        return table;
    }

    private static InvalidDataException Invalid(string message) => new(message);
    private static NotSupportedException Unsupported(string feature) => new(
        $"PNG conversion does not support {feature}. Register the original or pre-generated variants as pass-through assets.");

#if !NET11_0_OR_GREATER
    private sealed class ExactZlibInput(ReadOnlyMemory<byte> data, CancellationToken cancellationToken) : Stream
    {
        public int BytesRead { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position { get => BytesRead; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (buffer.IsEmpty)
                return 0;
            if (BytesRead == data.Length)
                throw Invalid("PNG zlib stream is truncated before its end marker or checksum.");
            buffer[0] = data.Span[BytesRead++];
            return 1;
        }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
#endif
}
