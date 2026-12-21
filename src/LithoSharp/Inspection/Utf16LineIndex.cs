namespace LithoSharp.Inspection;

internal sealed class Utf16LineIndex
{
    private readonly List<int> starts = [0];

    internal Utf16LineIndex(string text)
    {
        Length = text.Length;
        var offset = 0;
        while (offset < text.Length)
        {
            var length = text.AsSpan(offset).IndexOfAny('\r', '\n');
            if (length < 0)
                break;
            offset += length + 1;
            if (text[offset - 1] == '\r' && offset < text.Length && text[offset] == '\n')
                offset++;
            starts.Add(offset);
        }
    }

    internal int Length { get; }

    internal (int Line, int Column) GetLinePosition(int offset)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset, Length);
        var line = starts.BinarySearch(offset);
        if (line < 0)
            line = ~line - 1;
        return (line + 1, offset - starts[line] + 1);
    }
}
