using System.Text.Json;
using LithoSharp.Inspection;

namespace LithoSharp.LanguageServer;

public sealed partial class LspServer
{
    private sealed class ActiveLine(int number, int start, int length, string text)
    {
        private string? materialized;
        internal int Number { get; } = number;
        internal int Start { get; } = start;
        internal int OriginalLength { get; } = length;
        internal string Text { get; } = text;

        internal string Materialize(string source) => materialized ??= Prefix(source, source.Length);

        internal string Prefix(string source, int end) =>
            string.Concat(source.AsSpan(0, Start), Text, source.AsSpan(Start + OriginalLength, end - Start - OriginalLength));
    }

    private static bool ApplyRange(ref string text, JsonElement change, (int Line, int Character) start,
        (int Line, int Character) end, string replacement, out DocumentTextChange edit)
    {
        edit = default;
        if (!TryOffset(text, start, out var startOffset)
            || !TryOffset(text, end, out var endOffset)
            || startOffset > endOffset
            || change.TryGetProperty("rangeLength", out var length) && (length.ValueKind != JsonValueKind.Number
                || !length.TryGetInt32(out var value) || value != endOffset - startOffset))
            return false;
        edit = new DocumentTextChange(startOffset, endOffset - startOffset, replacement);
        text = string.Concat(text.AsSpan(0, startOffset), replacement, text.AsSpan(endOffset));
        return true;
    }

    private static DocumentBuffer? EditLine(DocumentBuffer buffer, long version, JsonElement change)
    {
        if (change.ValueKind != JsonValueKind.Object || !change.TryGetProperty("range", out var range)
            || range.ValueKind != JsonValueKind.Object || !TryPosition(range, "start", out var start)
            || !TryPosition(range, "end", out var end) || start.Line != end.Line
            || !TryString(change, "text", out var replacement) || replacement.Length > 4096
            || replacement.AsSpan().ContainsAny('\r', '\n'))
            return null;

        var source = buffer.Source;
        var previous = buffer.Line;
        if (previous is not null && (previous.Number != start.Line
            || buffer.Paragraph is null && previous.Start >= buffer.Facts!.BodyStartOffset))
        {
            if (buffer.Paragraph is not null)
                return null;
            source = buffer.Text;
            previous = null;
        }
        if (previous is null)
        {
            if (!TryOffset(source, (start.Line, 0), out var offset))
                return null;
            var length = source.AsSpan(offset).IndexOfAny('\r', '\n');
            if (length is < 0 or > 4096)
                return null;
            previous = new(start.Line, offset, length, source.Substring(offset, length));
        }
        var text = previous.Text;
        if (!ApplyRange(ref text, change, (0, start.Character), (0, end.Character), replacement, out var edit)
            || text.Length > 4096)
            return null;
        var line = new ActiveLine(start.Line, previous.Start, previous.OriginalLength, text);
        var facts = buffer.Facts!;
        DocumentInfo? header = null;
        ParagraphInspection? paragraph = null;
        if (previous.Start < facts.BodyStartOffset)
        {
            if (buffer.InspectionContext is not null || buffer.Paragraph is not null || facts.BodyStartOffset > 65536
                || start.Line < 1 || start.Line + 1 >= facts.BodyStartLine - 1)
                return null;
            var boundary = facts.BodyStartOffset - previous.Text.Length + previous.OriginalLength;
            if (boundary < line.Start + line.OriginalLength || boundary > source.Length)
                return null;
            header = DocumentInspection.TryInspectHeader(facts, line.Prefix(source, boundary));
            if (header is null)
                return null;
        }
        else
        {
            paragraph = ParagraphInspection.TryApply(facts, buffer.Paragraph, source, previous.Start,
                previous.Text, text, edit);
            if (paragraph is null)
                return null;
        }
        return new DocumentBuffer
        {
            Uri = buffer.Uri,
            File = buffer.File,
            LanguageId = buffer.LanguageId,
            Version = version,
            Source = source,
            Line = line,
            OpenGeneration = buffer.OpenGeneration,
            Inspection = header,
            Paragraph = paragraph,
            InspectionContext = buffer.InspectionContext,
            InspectionGeneration = buffer.InspectionGeneration,
        };
    }
}
