namespace LithoSharp.HtmlParsing;

internal sealed record HtmlLiteralFacts(HtmlTokenizationStatus Status,
    IReadOnlyList<HtmlLiteralUrl> Urls, IReadOnlyList<HtmlTreeDiagnostic> Diagnostics,
    IReadOnlyList<HtmlTokenizationDiagnostic> TokenizerDiagnostics, IReadOnlyList<HtmlLiteralCss> CssInputs)
{
    internal IReadOnlyList<string> Anchors { get; init; } = Array.Empty<string>();
    internal bool AllowsClosedAnchors { get; init; }

    internal static HtmlLiteralFacts Parse(string source, HtmlTreeOptions? options = null,
        HtmlTreeLimits? limits = null, CancellationToken cancellationToken = default)
    {
        if (source is null)
            throw new ArgumentNullException(nameof(source));
        limits ??= new();
        limits.Validate();
        try
        {
            return new Scanner(source, options ?? new(), limits, cancellationToken).Scan();
        }
        catch (HtmlTokenizerBudgetException error)
        {
            var failed = error.Code is "input-char-budget" or "input-byte-budget";
            return new(failed ? HtmlTokenizationStatus.Failed : HtmlTokenizationStatus.Partial,
                Array.Empty<HtmlLiteralUrl>(), new[] { new HtmlTreeDiagnostic(error.Code, default, true) },
                new[] { new HtmlTokenizationDiagnostic(error.Code, default, 1, 1) }, Array.Empty<HtmlLiteralCss>());
        }
    }

    private sealed class Scanner(string source, HtmlTreeOptions options, HtmlTreeLimits limits, CancellationToken cancellation)
    {
        private sealed record Frame(string Name, string ChildrenNamespace, bool Inert, HtmlTextBuilder? Style);

        private readonly HtmlSource input = new(source, limits.Tokenizer, cancellation);
        private readonly List<Frame> stack = [];
        private readonly List<HtmlLiteralUrl> urls = [];
        private readonly List<string> anchors = [];
        private readonly List<HtmlLiteralCss> css = [];
        private readonly List<HtmlTokenizationDiagnostic> diagnostics = [];
        private bool staticMarkup = true;
        private int cursor;
        private int operations;
        private int tokens;
        private int nodes = options.Fragment is null ? 4 : 1;

        internal HtmlLiteralFacts Scan()
        {
            var context = options.Fragment;
            stack.Add(new(context?.Name ?? "", context?.Namespace ?? HtmlNamespaces.Html, false, null));
            while (cursor < source.Length)
            {
                cancellation.ThrowIfCancellationRequested();
                if (++operations > limits.MaxOperations)
                    throw new HtmlTokenizerBudgetException("tree-operation-budget");
                if (++tokens > limits.Tokenizer.MaxTokens)
                    throw new HtmlTokenizerBudgetException("token-budget");
                var opening = source.IndexOf('<', cursor);
                if (opening != cursor)
                {
                    var end = opening < 0 ? source.Length : opening;
                    AddText(cursor, end, false);
                    cursor = end;
                    continue;
                }
                if (At("<!--"))
                {
                    Skip("-->");
                    continue;
                }
                if (At("<![CDATA[") && Top.ChildrenNamespace != HtmlNamespaces.Html)
                {
                    var start = cursor + 9;
                    Skip("]]>");
                    AddText(start, Math.Max(start, cursor - 3), true);
                    continue;
                }
                if (At("<!") || At("<?"))
                {
                    Skip(">");
                    continue;
                }
                var startTag = cursor++;
                var closing = cursor < source.Length && source[cursor] == '/';
                if (closing)
                    cursor++;
                if (cursor == source.Length || source[cursor] is not (>= 'A' and <= 'Z' or >= 'a' and <= 'z'))
                    continue;
                var startName = cursor;
                while (cursor < source.Length && !HtmlSource.Space(source[cursor]) && source[cursor] is not ('/' or '>'))
                    cursor++;
                var name = HtmlSource.Lower(source.Substring(startName, cursor - startName));
                var attributes = ReadAttributes(out var selfClosing);
                if (closing)
                {
                    var match = stack.FindLastIndex(frame => frame.Name == name);
                    if (match > 0)
                        Pop(match);
                    else
                        staticMarkup = false;
                }
                else
                    Open(name, new(startTag, cursor - startTag), attributes, selfClosing);
            }
            Pop(1);
            return new(HtmlTokenizationStatus.Complete, urls.AsReadOnly(), Array.Empty<HtmlTreeDiagnostic>(), diagnostics.AsReadOnly(), css.AsReadOnly())
            {
                Anchors = anchors.AsReadOnly(),
                AllowsClosedAnchors = staticMarkup
            };
        }

        private Frame Top => stack[stack.Count - 1];
        private bool At(string value) => string.CompareOrdinal(source, cursor, value, 0, value.Length) == 0;

        private void Skip(string terminator)
        {
            var end = source.IndexOf(terminator, cursor, StringComparison.Ordinal);
            cursor = end < 0 ? source.Length : end + terminator.Length;
        }

        private List<HtmlAttribute> ReadAttributes(out bool selfClosing)
        {
            var attributes = new List<HtmlAttribute>();
            var count = 0;
            while (cursor < source.Length)
            {
                if (source[cursor] == '>')
                {
                    selfClosing = source[cursor - 1] == '/';
                    cursor++;
                    return attributes;
                }
                if (HtmlSource.Space(source[cursor]) || source[cursor] == '/')
                {
                    cursor++;
                    continue;
                }
                if (++count > limits.Tokenizer.MaxAttributesPerTag || count > limits.MaxAttributesPerElement)
                    throw new HtmlTokenizerBudgetException("attribute-budget");
                var attribute = input.Attribute(ref cursor, source.Length);
                if (!attributes.Any(a => a.Name.Value == attribute.Name.Value))
                    attributes.Add(attribute);
                else
                {
                    var span = attribute.Name.Source;
                    var position = input.Position(span.Start);
                    if (diagnostics.Count >= limits.Tokenizer.MaxDiagnostics)
                        throw new HtmlTokenizerBudgetException("diagnostic-budget");
                    diagnostics.Add(new("duplicate-attribute", span, position.Line, position.Column));
                }
            }
            throw new HtmlTokenizerBudgetException("unfinished-tag");
        }

        private void Open(string name, HtmlSpan span, List<HtmlAttribute> attributes, bool selfClosing)
        {
            if (++nodes > limits.MaxNodes)
                throw new HtmlTokenizerBudgetException("tree-node-budget");
            if (stack.Count > limits.MaxDepth)
                throw new HtmlTokenizerBudgetException("tree-depth-budget");
            string? Attribute(string key) => attributes.FirstOrDefault(a => a.Name.Value == key)?.Value.Value;
            var ns = name switch
            {
                "svg" => HtmlNamespaces.Svg,
                "math" => HtmlNamespaces.MathMl,
                "div" or "p" or "img" or "table" or "body" or "br" or "span" or "b" or "i" => HtmlNamespaces.Html,
                _ => Top.ChildrenNamespace
            };
            var html = ns == HtmlNamespaces.Html;
            if (html && name == "template" && Attribute("shadowrootmode") is { } shadow && HtmlSource.Lower(shadow) is "open" or "closed")
                throw new HtmlTokenizerBudgetException("unsupported-declarative-shadow-root");
            if (!Top.Inert)
            {
                if (!html || name is "script" or "base" or "iframe" or "select" or "frameset" || name.IndexOf('-') >= 0
                    || attributes.Any(a => a.Name.Value == "srcdoc" || a.Name.Value.StartsWith("on", StringComparison.Ordinal)))
                    staticMarkup = false;
                foreach (var attribute in attributes)
                    Observe(name, ns, span, attribute, Attribute("rel"));
            }

            if (html && name is "area" or "base" or "br" or "col" or "embed" or "hr" or "img" or "input"
                or "link" or "meta" or "param" or "source" or "track" or "wbr" or "frame" || !html && selfClosing)
                return;
            if (html && name == "plaintext")
            {
                cursor = source.Length;
                return;
            }
            var children = ns switch
            {
                HtmlNamespaces.Svg when name is "foreignobject" or "title" or "desc" => HtmlNamespaces.Html,
                HtmlNamespaces.MathMl when name is "mi" or "mo" or "mn" or "ms" or "mtext" => HtmlNamespaces.Html,
                HtmlNamespaces.MathMl when name == "annotation-xml" &&
                    HtmlSource.Lower(Attribute("encoding") ?? "") is "text/html" or "application/xhtml+xml" => HtmlNamespaces.Html,
                _ => ns
            };
            var style = !Top.Inert && name == "style" ? new HtmlTextBuilder(cursor, limits.Tokenizer.MaxDecodedChars, (_, _) => { }) : null;
            stack.Add(new(name, children, Top.Inert || (html && name == "template"), style));
            if (html && (name is "script" or "style" or "xmp" or "iframe" or "noembed" or "noframes" or "textarea" or "title"
                || name == "noscript" && options.Scripting))
            {
                var end = RawEnd(name);
                AddText(cursor, end, true);
                cursor = end;
            }
        }

        private int RawEnd(string name)
        {
            var closing = "</" + name;
            var index = cursor;
            while ((index = source.IndexOf(closing, index, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                cancellation.ThrowIfCancellationRequested();
                var after = index + closing.Length;
                if (after < source.Length && (HtmlSource.Space(source[after]) || source[after] is '>' or '/'))
                {
                    if (name == "script" && source.IndexOf("<script", cursor, index - cursor, StringComparison.OrdinalIgnoreCase) >= 0
                        && source.IndexOf("<!--", cursor, index - cursor, StringComparison.Ordinal) >= 0)
                        throw new HtmlTokenizerBudgetException("ambiguous-script-boundary");
                    return index;
                }
                index = after;
            }
            return source.Length;
        }

        private void Observe(string name, string ns, HtmlSpan element, HtmlAttribute attribute, string? rel)
        {
            var key = attribute.Name.Value;
            if ((key == "id" || name == "a" && key == "name") && attribute.Value.Value.Length != 0)
                anchors.Add(attribute.Value.Value);
            if (key == "style" && name != "style")
                css.Add(new(attribute.Value, false));
            var xlink = ns != HtmlNamespaces.Html && key == "xlink:href";
            if (!(key is "href" or "src" or "srcset" or "poster" or "action" or "formaction" || xlink || name == "object" && key == "data"))
                return;
            var span = attribute.Value.Source;
            var position = input.Position(span.Start);
            if (ns == HtmlNamespaces.Svg)
                name = name switch { "lineargradient" => "linearGradient", "radialgradient" => "radialGradient", "foreignobject" => "foreignObject", _ => name };
            urls.Add(new(name, ns, element, xlink ? "href" : key, xlink ? HtmlNamespaces.XLink : null, xlink ? "xlink" : null,
                attribute.Name, source.Substring(span.Start, span.Length), attribute.Value, position.Line, position.Column, rel));
        }

        private void AddText(int start, int end, bool raw)
        {
            if (Top.Inert || stack.FindLast(frame => frame.Style is not null)?.Style is not { } style)
                return;
            var text = input.Decode(start, end, raw: raw);
            foreach (var part in text.Segments)
                style.Append(text.Value.Substring(part.ValueStart, part.ValueLength), part.Source);
        }

        private void Pop(int index)
        {
            while (stack.Count > index)
            {
                if (Top.Style is { } style)
                    css.Add(new(style.Build(), true));
                stack.RemoveAt(stack.Count - 1);
            }
        }
    }
}

internal sealed record HtmlLiteralUrl(string ElementName, string ElementNamespace, HtmlSpan? ElementSource,
    string AttributeName, string? AttributeNamespace, string? AttributePrefix, HtmlText RawName,
    string RawValue, HtmlText Value, int Line, int Column, string? Rel = null);

internal sealed record HtmlLiteralCss(HtmlText Input, bool IncludeImports);
