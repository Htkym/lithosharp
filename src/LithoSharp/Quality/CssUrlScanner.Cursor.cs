using System.Text;
using LithoSharp.HtmlParsing;

namespace LithoSharp.Quality;

internal static partial class CssUrlScanner
{
    private sealed class Cursor(string css, CancellationToken cancellationToken, Budget? budget)
    {
        internal int Index;
        internal void Step()
        {
            cancellationToken.ThrowIfCancellationRequested();
            budget?.Step();
        }

        internal string ReadName()
        {
            var value = new StringBuilder();
            while (Index < css.Length)
            {
                Step();
                if (IsName(css[Index]))
                    AppendCurrent(value);
                else if (ValidEscape())
                {
                    Index++;
                    AppendEscape(value);
                }
                else
                    break;
            }
            return value.ToString();
        }

        internal Candidate? ReadUrl()
        {
            SkipWhitespace();
            if (Index < css.Length && css[Index] is '\'' or '"')
            {
                var quoted = ReadQuoted();
                while (true)
                {
                    SkipWhitespace();
                    if (!SkipComment())
                        break;
                }
                if (quoted is not null && (Index == css.Length || css[Index] == ')'))
                {
                    if (Index < css.Length)
                        Index++;
                    return quoted;
                }
                SkipFunction();
                return null;
            }
            var start = Index;
            var value = new StringBuilder();
            var mapping = new List<HtmlTextSegment>();
            while (Index < css.Length)
            {
                Step();
                var c = css[Index];
                if (c == ')')
                {
                    var end = Index++;
                    return MakeCandidate(value, start, end, mapping);
                }
                if (IsWhitespace(c))
                {
                    var end = Index;
                    SkipWhitespace();
                    if (Index == css.Length)
                        return MakeCandidate(value, start, end, mapping);
                    if (css[Index] == ')')
                    {
                        Index++;
                        return MakeCandidate(value, start, end, mapping);
                    }
                    break;
                }
                if (c is '\'' or '"' or '(' || IsNonPrintable(c))
                    break;
                if (c == '\\')
                {
                    if (!ValidEscape())
                        break;
                    var escapeStart = Index++;
                    AppendEscape(value, mapping, escapeStart);
                }
                else
                    AppendCurrent(value, mapping);
            }
            if (Index == css.Length)
                return MakeCandidate(value, start, Index, mapping);
            while (Index < css.Length)
            {
                Step();
                if (css[Index] == ')')
                {
                    Index++;
                    break;
                }
                if (ValidEscape())
                {
                    Index++;
                    AppendEscape(null);
                }
                else
                    Index++;
            }
            return null;
        }

        internal Candidate? ReadQuoted()
        {
            var start = Index + 1;
            var quote = css[Index++];
            var value = new StringBuilder();
            var mapping = new List<HtmlTextSegment>();
            while (Index < css.Length)
            {
                Step();
                if (css[Index] == quote)
                {
                    var end = Index++;
                    return MakeCandidate(value, start, end, mapping);
                }
                if (IsNewline(css[Index]))
                    return null; // Bad string; leave newline for recovery.
                if (css[Index] == '\\')
                {
                    var escapeStart = Index++;
                    if (Index == css.Length)
                        break; // String escape at EOF adds nothing.
                    if (IsNewline(css[Index]))
                        SkipNewline();
                    else
                        AppendEscape(value, mapping, escapeStart);
                }
                else
                    AppendCurrent(value, mapping);
            }
            return MakeCandidate(value, start, Index, mapping); // CSS string/function EOF recovery.
        }

        private void AppendEscape(StringBuilder? value, List<HtmlTextSegment>? mapping = null, int sourceStart = -1)
        {
            var before = value?.Length ?? 0;
            if (Index == css.Length)
                value?.Append('\uFFFD');
            else if (IsHex(css[Index]))
            {
                var codePoint = 0;
                for (var count = 0; count < 6 && Index < css.Length && IsHex(css[Index]); count++, Index++)
                {
                    var c = css[Index];
                    codePoint = codePoint * 16 + (c <= '9' ? c - '0' : (c | 32) - 'a' + 10);
                }
                if (Index < css.Length && IsWhitespace(css[Index]))
                {
                    if (IsNewline(css[Index]))
                        SkipNewline();
                    else
                        Index++;
                }
                if (codePoint == 0 || codePoint > 0x10FFFF || codePoint is >= 0xD800 and <= 0xDFFF)
                    value?.Append('\uFFFD');
                else
                    value?.Append(char.ConvertFromUtf32(codePoint));
            }
            else
                AppendCurrent(value);
            AddMapping(mapping, before, (value?.Length ?? 0) - before, new(sourceStart, Index - sourceStart));
        }

        private void AppendCurrent(StringBuilder? value, List<HtmlTextSegment>? mapping = null)
        {
            var start = Index;
            var before = value?.Length ?? 0;
            var c = css[Index++];
            if (c == '\0')
                value?.Append('\uFFFD');
            else if (char.IsHighSurrogate(c) && Index < css.Length && char.IsLowSurrogate(css[Index]))
            {
                value?.Append(c).Append(css[Index]);
                Index++;
            }
            else
                value?.Append(char.IsSurrogate(c) ? '\uFFFD' : c);
            AddMapping(mapping, before, (value?.Length ?? 0) - before, new(start, Index - start));
        }

        private Candidate MakeCandidate(StringBuilder value, int start, int end, List<HtmlTextSegment> mapping) =>
            new(value.ToString(), new(start, end - start), Array.AsReadOnly(mapping.ToArray()));

        private void AddMapping(List<HtmlTextSegment>? mapping, int start, int length, HtmlSpan source)
        {
            if (mapping is null || length == 0)
                return;
            if (mapping.Count > 0 && mapping[mapping.Count - 1] is { } previous && previous.ValueLength == previous.Source.Length
                && length == source.Length && previous.Source.End == source.Start)
                mapping[mapping.Count - 1] = previous with
                {
                    ValueLength = previous.ValueLength + length,
                    Source = new(previous.Source.Start, previous.Source.Length + source.Length)
                };
            else
                mapping.Add(new(start, length, source));
        }

        internal bool SkipComment()
        {
            if (Index + 1 >= css.Length || css[Index] != '/' || css[Index + 1] != '*')
                return false;
            Index += 2;
            while (Index + 1 < css.Length)
            {
                Step();
                if (css[Index] == '*' && css[Index + 1] == '/')
                {
                    Index += 2;
                    return true;
                }
                Index++;
            }
            Index = css.Length;
            return true;
        }

        private void SkipFunction()
        {
            var depth = 1;
            while (Index < css.Length && depth != 0)
            {
                Step();
                if (SkipComment())
                    continue;
                if (css[Index] is '\'' or '"')
                {
                    ReadQuoted();
                    continue;
                }
                if (ValidEscape())
                {
                    Index++;
                    AppendEscape(null);
                    continue;
                }
                if (css[Index] == '(')
                    depth++;
                else if (css[Index] == ')')
                    depth--;
                Index++;
            }
        }

        internal void SkipWhitespace()
        {
            while (Index < css.Length && IsWhitespace(css[Index]))
            {
                Step();
                Index++;
            }
        }

        private void SkipNewline()
        {
            if (css[Index++] == '\r' && Index < css.Length && css[Index] == '\n')
                Index++;
        }

        internal bool ValidEscape() => Index < css.Length && css[Index] == '\\'
            && (Index + 1 == css.Length || !IsNewline(css[Index + 1]));
    }
}
