namespace LithoSharp;

internal static class CodeHighlighter
{
    private const string Keywords = " abstract as async await base bool break byte case catch char class const continue decimal default delegate do double else enum event explicit export extends false finally fixed float for foreach from function get global if implements import in init int interface internal is let lock long namespace new null object operator out override params partial private protected public readonly record ref required return sealed set short static string struct super switch this throw true try type typeof undefined using var virtual void while with yield then fi done esac echo local param process begin end ";

    internal static HtmlNode Highlight(string text, string? info)
    {
        var language = info?.Split([' ', '\t'], 2)[0].ToLowerInvariant();
        var shell = language is "sh" or "bash" or "pwsh" or "powershell";
        var markup = language is "html" or "xml";
        var yaml = language is "yaml" or "yml";
        var script = language is "ts" or "js" or "cs" or "csharp";
        var scan = shell || markup || yaml || script || language == "json";
        var lines = new List<(int First, int Last)>();
        if (info?.IndexOf('{') is >= 0 and var start && info.IndexOf('}', start) is var end && end > start)
        {
            foreach (var range in info[(start + 1)..end].Split(','))
            {
                var parts = range.Split('-', 2);
                if (int.TryParse(parts[0], out var first) && first > 0 && int.TryParse(parts[^1], out var last) && last >= first)
                    lines.Add((first, last));
            }
        }

        var code = new HtmlNode("code").With(("class", string.IsNullOrEmpty(language) ? null : "language-" + language));
        if (!scan && lines.Count == 0)
            return code.Nest([HtmlNode.Text(text)]);

        var tokens = new List<HtmlNode>();
        string? closeComment = null;
        var number = 0;
        var offset = 0;
        while (offset < text.Length)
        {
            var newline = text.IndexOf('\n', offset);
            var line = text[offset..(newline < 0 ? text.Length : newline)];
            number++;
            var selected = lines.Any(range => range.First <= number && number <= range.Last);
            var children = selected ? new List<HtmlNode>() : tokens;
            if (scan)
                Scan(line, children);
            else
                children.Add(HtmlNode.Text(line));
            if (selected)
                tokens.Add(HtmlNode.Element("span", [.. children]).With(("class", "ls-code-line is-highlighted")));
            if (newline < 0)
                break;
            tokens.Add(HtmlNode.Text("\n"));
            offset = newline + 1;
        }
        return code.Nest([.. tokens]);

        void Scan(string line, List<HtmlNode> output)
        {
            var plain = 0;
            for (var i = 0; i < line.Length;)
            {
                var begin = i;
                var c = line[i++];
                var rest = line.AsSpan(begin);
                string? kind = null;
                if (closeComment is not null || script && rest.StartsWith("/*") || markup && rest.StartsWith("<!--"))
                {
                    closeComment ??= markup ? "-->" : "*/";
                    var close = line.IndexOf(closeComment, begin, StringComparison.Ordinal);
                    i = close < 0 ? line.Length : close + closeComment.Length;
                    if (close >= 0)
                        closeComment = null;
                    kind = "cmt";
                }
                else if (script && rest.StartsWith("//") || (shell || yaml) && c == '#')
                {
                    i = line.Length;
                    kind = "cmt";
                }
                else if (c is '"' or '\'' || c == (char)96 && language is "js" or "ts")
                {
                    while (i < line.Length)
                    {
                        var next = line[i++];
                        if (next == c)
                            break;
                        if (next == '\\' && i < line.Length)
                            i++;
                    }
                    kind = line.AsSpan(i).TrimStart().StartsWith(":") ? "attr" : "str";
                }
                else if (char.IsAsciiDigit(c))
                {
                    while (i < line.Length && (char.IsAsciiHexDigit(line[i]) || line[i] is '.' or '_' or 'x'))
                        i++;
                    kind = "num";
                }
                else if (char.IsLetter(c) || c is '_' or '$')
                {
                    while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] == '_' || (markup || yaml || shell) && line[i] == '-'))
                        i++;
                    var word = line[begin..i];
                    if (markup && begin > 0 && line[begin - 1] is '<' or '/')
                        kind = "typ";
                    else if (markup && line.AsSpan(i).TrimStart().StartsWith("=") || yaml && line.AsSpan(i).TrimStart().StartsWith(":") || shell && c == '$')
                        kind = "attr";
                    else if (Keywords.Contains(" " + word + " ", StringComparison.Ordinal))
                        kind = "kw";
                    else if (script && char.IsUpper(c))
                        kind = "typ";
                }
                else if ("[]{}();:,.=<>+-!|&".Contains(c))
                    kind = "pun";
                if (kind is null)
                    continue;
                if (begin > plain)
                    output.Add(HtmlNode.Text(line[plain..begin]));
                output.Add(new HtmlNode("span", line[begin..i]).With(("class", "ls-tok-" + kind)));
                plain = i;
            }
            if (plain < line.Length)
                output.Add(HtmlNode.Text(line[plain..]));
        }
    }
}
