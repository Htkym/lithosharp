using System.Text;

namespace LithoSharp.HtmlParsing;

internal sealed class HtmlSource
{
    private readonly string source;
    private readonly HtmlTokenizerLimits limits;
    private readonly CancellationToken cancellation;
    private int decoded;
    private int segments;
    private int[]? lines;

    internal HtmlSource(string source, HtmlTokenizerLimits limits, CancellationToken cancellation)
    {
        this.source = source;
        this.limits = limits;
        this.cancellation = cancellation;
        cancellation.ThrowIfCancellationRequested();
        if (source.Length > limits.MaxInputChars)
            throw new HtmlTokenizerBudgetException("input-char-budget");
        if (Encoding.UTF8.GetByteCount(source) > limits.MaxInputUtf8Bytes)
            throw new HtmlTokenizerBudgetException("input-byte-budget");
    }

    internal static bool Space(char c) => c is ' ' or '\n' or '\r' or '\t' or '\f';

    internal static string Lower(string value)
    {
        if (!value.Any(c => c is >= 'A' and <= 'Z'))
            return value;
        return string.Concat(value.Select(c => c is >= 'A' and <= 'Z' ? (char)(c + 32) : c));
    }

    internal (int Line, int Column) Position(int offset)
    {
        if (lines is null)
        {
            var starts = new List<int> { 0 };
            for (var i = 0; i < source.Length; i++)
            {
                if (source[i] == '\r' && i + 1 < source.Length && source[i + 1] == '\n')
                    i++;
                if (source[i] is '\n' or '\r')
                    starts.Add(i + 1);
            }
            lines = starts.ToArray();
        }
        var line = Array.BinarySearch(lines, offset);
        if (line < 0)
            line = ~line - 1;
        return (line + 1, offset - lines[line] + 1);
    }

    internal HtmlAttribute Attribute(ref int cursor, int end)
    {
        cancellation.ThrowIfCancellationRequested();
        var start = cursor++;
        while (cursor < end && !Space(source[cursor]) && source[cursor] is not ('=' or '/' or '>'))
            cursor++;
        var nameSpan = new HtmlSpan(start, cursor - start);
        Reserve(nameSpan.Length, true);
        var name = new HtmlText(Lower(source.Substring(start, nameSpan.Length)).Replace('\0', '\uFFFD'), nameSpan,
            new[] { new HtmlTextSegment(0, nameSpan.Length, nameSpan) });
        while (cursor < end && Space(source[cursor]))
            cursor++;
        if (cursor >= end || source[cursor] != '=')
            return new(name, new("", new(start, 0), Array.Empty<HtmlTextSegment>()));
        cursor++;
        while (cursor < end && Space(source[cursor]))
            cursor++;
        var quoted = cursor < end && source[cursor] is '\'' or '"';
        var quote = quoted ? source[cursor++] : '\0';
        var valueStart = cursor;
        while (cursor < end && (quoted ? source[cursor] != quote : !Space(source[cursor]) && source[cursor] != '>'))
            cursor++;
        var value = Decode(valueStart, cursor, attribute: true);
        if (quoted && cursor < end)
            cursor++;
        return new(name, value);
    }

    internal HtmlText Decode(int start, int end, bool attribute = false, bool raw = false)
    {
        var text = new HtmlTextBuilder(start, attribute ? limits.MaxValueChars : int.MaxValue, Reserve);
        for (var cursor = start; cursor < end;)
        {
            cancellation.ThrowIfCancellationRequested();
            var from = cursor;
            if (source[cursor] == '\r')
            {
                cursor++;
                if (cursor < end && source[cursor] == '\n')
                    cursor++;
                text.Append("\n", new(from, cursor - from));
            }
            else if (source[cursor] == '\0')
            {
                if (attribute || raw)
                    text.Append("\uFFFD", new(cursor, 1));
                cursor++;
            }
            else if (!raw && source[cursor] == '&')
            {
                var reference = HtmlCharacterReferences.Read(source, cursor, attribute, cancellation);
                if (reference.RawLength <= end - cursor)
                {
                    text.Append(reference.Value, new(cursor, reference.RawLength));
                    cursor += reference.RawLength;
                }
                else
                    text.Append("&", new(cursor++, 1));
            }
            else
            {
                while (cursor < end && source[cursor] is not ('\r' or '\0') && (raw || source[cursor] != '&'))
                    cursor++;
                text.Append(source.Substring(from, cursor - from), new(from, cursor - from));
            }
        }
        return text.Build();
    }

    internal void Reserve(int length, bool newSegment)
    {
        if (length > limits.MaxDecodedChars - decoded)
            throw new HtmlTokenizerBudgetException("decoded-char-budget");
        decoded += length;
        if (newSegment && ++segments > limits.MaxSourceSegments)
            throw new HtmlTokenizerBudgetException("source-segment-budget");
    }
}
