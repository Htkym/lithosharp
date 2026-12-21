using AngleSharp.Dom;
using AngleSharp.Html.Construction;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Dom.Events;
using AngleSharp.Html.Parser;
using AngleSharp.Html.Parser.Tokens;
using AngleSharp.Html.Parser.Tokens.Struct;
using AngleSharp.Text;

namespace LithoSharp.HtmlParsing;

internal sealed class ExternalHtmlReader(string source, HtmlTreeOptions options, HtmlTreeLimits limits, CancellationToken cancellation)
{
    private readonly HtmlSource input = new(source, limits.Tokenizer, cancellation);
    private readonly List<HtmlTreeNode> nodes = [];
    private readonly List<HtmlTreeDiagnostic> diagnostics = [];
    private readonly Dictionary<int, Opening> openings = [];
    private readonly Dictionary<string, Queue<Opening>> foreignRoots = [];
    private readonly Queue<Opening> recoveredBreaks = [];
    private readonly HashSet<int> inheritedForms = [];
    private readonly List<CharacterData> characters = [];
    private int nextCharacter;
    private int tokens;
    private int operations;
    private int attributeCount;
    private int templateDepth;
    private bool hasForm = options.Fragment is { Namespace: HtmlNamespaces.Html, Name: not "template", HasExternalFormAncestor: true }
        or { Namespace: HtmlNamespaces.Html, Name: "form" };
    private int created;
    private bool hasDoctype;
    private bool ignoredNull;
    private Dictionary<(string Tag, string Name, string Value), HtmlAttribute?>? originals;
    private IElement? lastElement;
    private HtmlDocumentMode mode = options.Fragment?.OwnerDocumentMode ?? HtmlDocumentMode.Quirks;

    private sealed record Opening(HtmlSpan Span, string Name, IReadOnlyList<HtmlAttribute> Attributes);
    private sealed record CharacterData(HtmlSpan Span, string Value)
    {
        internal bool Used { get; set; }
    }

    internal static CompactHtmlTree Parse(string source, HtmlTreeOptions? options = null,
        HtmlTreeLimits? limits = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        limits ??= new();
        limits.Validate();
        options ??= new();
        try
        {
            return new ExternalHtmlReader(source, options, limits, cancellationToken).Read();
        }
        catch (HtmlTokenizerBudgetException error)
        {
            var failed = error.Code is "input-char-budget" or "input-byte-budget";
            return new(0, options.Fragment is not null, [], failed ? HtmlTokenizationStatus.Failed : HtmlTokenizationStatus.Partial,
                HtmlDocumentMode.NoQuirks, [new(error.Code, default, true)], [new(error.Code, default, 1, 1)]);
        }
    }

    private CompactHtmlTree Read()
    {
        var parser = new HtmlParser(new HtmlParserOptions
        {
            IsScripting = options.Scripting,
            IsSupportingProcessingInstructions = true,
            IsKeepingSourceReferences = true,
            MaximumDepth = limits.MaxDepth == int.MaxValue ? int.MaxValue : limits.MaxDepth + 1,
            OnToken = Observe,
            OnCreated = (element, _) =>
            {
                if (++created > limits.MaxNodes)
                    throw new HtmlTokenizerBudgetException("tree-node-budget");
                if (created == 1 && element.Owner is IConstructableDocument owner)
                    owner.QuirksMode = mode switch
                    {
                        HtmlDocumentMode.Quirks => QuirksMode.On,
                        HtmlDocumentMode.LimitedQuirks => QuirksMode.Limited,
                        _ => QuirksMode.Off
                    };
                lastElement = element;
            },
            ShouldEmitAttribute = (ref StructHtmlToken _, ReadOnlyMemory<char> _) =>
                ++attributeCount <= limits.Tokenizer.MaxAttributesPerTag ? true : throw new HtmlTokenizerBudgetException("attribute-budget")
        });
        parser.Error += (_, e) =>
        {
            if (e is HtmlErrorEvent error && diagnostics.Count <= limits.MaxDiagnostics)
            {
                ignoredNull |= error.Position.Index >= 0 && error.Position.Index < source.Length && source[error.Position.Index] == '\0';
                diagnostics.Add(new($"html-{error.Code}", new(Math.Clamp(error.Position.Index, 0, source.Length), 0)));
            }
        };

        if (options.Fragment is { } fragment)
        {
            if (string.IsNullOrWhiteSpace(fragment.Name) || fragment.Namespace is not (HtmlNamespaces.Html or HtmlNamespaces.Svg or HtmlNamespaces.MathMl)
                || !Enum.IsDefined(fragment.OwnerDocumentMode))
                throw new ArgumentException("Invalid fragment context.", nameof(options));
            using var owner = new HtmlParser().ParseDocument(mode == HtmlDocumentMode.Quirks ? "" : "<!doctype html>");
            var context = owner.CreateElement(fragment.Namespace, fragment.Name);
            foreach (var attribute in fragment.Attributes ?? [])
                context.SetAttribute(attribute.Name.Value, attribute.Value.Value);
            var children = parser.ParseFragment(source, fragment switch
            {
                { Namespace: HtmlNamespaces.Svg, Name: "title" } => owner.CreateElement(HtmlNamespaces.Svg, "desc"),
                { Namespace: HtmlNamespaces.Html, Name: "form" } => owner.CreateElement("div"),
                _ => context
            });
            Capture(context, null, 0, children);
        }
        else
        {
            using var document = parser.ParseDocument(source);
            Capture(document, null, 0);
        }
        Check();
        return new(0, options.Fragment is not null, nodes.AsReadOnly(), HtmlTokenizationStatus.Complete, mode,
            diagnostics.AsReadOnly(), []);
    }

    private void Check()
    {
        cancellation.ThrowIfCancellationRequested();
        if (++operations > limits.MaxOperations)
            throw new HtmlTokenizerBudgetException("tree-operation-budget");
        if (diagnostics.Count > limits.MaxDiagnostics)
            throw new HtmlTokenizerBudgetException("tree-diagnostic-budget");
        if (diagnostics.Count > limits.Tokenizer.MaxDiagnostics)
            throw new HtmlTokenizerBudgetException("diagnostic-budget");
    }

    private void Observe(HtmlToken token, TextRange range)
    {
        Check();
        attributeCount = 0;
        if (++tokens > limits.Tokenizer.MaxTokens)
            throw new HtmlTokenizerBudgetException("token-budget");
        if (lastElement is not null)
        {
            var depth = 0;
            for (var parent = lastElement.Parent; parent is not null; parent = parent.Parent)
            {
                Check();
                if (++depth > limits.MaxDepth)
                    throw new HtmlTokenizerBudgetException("tree-depth-budget");
            }
            lastElement = null;
        }

        var start = range.Start.Index;
        var end = Math.Min(source.Length, range.End.Index);
        var span = new HtmlSpan(start, end - start);
        if (token is HtmlDoctypeToken doc && options.Fragment is null && !hasDoctype && created == 0)
        {
            hasDoctype = true;
            var id = HtmlSource.Lower(doc.PublicIdentifier ?? "");
            var transitional = id.StartsWith("-//w3c//dtd html 4.01 transitional//", StringComparison.Ordinal)
                || id.StartsWith("-//w3c//dtd html 4.01 frameset//", StringComparison.Ordinal);
            mode = doc.IsFullQuirks || doc.IsQuirksForced || token.Name != "html" || transitional && string.IsNullOrEmpty(doc.SystemIdentifier)
                ? HtmlDocumentMode.Quirks : doc.IsLimitedQuirks || transitional ? HtmlDocumentMode.LimitedQuirks : HtmlDocumentMode.NoQuirks;
        }
        if (token.Type == HtmlTokenType.Character && token.Data.Length > 0)
        {
            var split = start;
            var count = 0;
            while (split < end && HtmlSource.Space(source[split]))
            {
                if (source[split++] == '\r' && split < end && source[split] == '\n')
                    split++;
                count++;
            }
            if (count > 0 && count < token.Data.Length)
            {
                characters.Add(new(new(start, split - start), token.Data[..count]));
                characters.Add(new(new(split, end - split), token.Data[count..]));
            }
            else
                characters.Add(new(span, token.Data));
        }
        if (token.Type == HtmlTokenType.EndTag && token.Name == "br")
            recoveredBreaks.Enqueue(new(span, token.Name, []));
        if (hasForm && token is HtmlTagToken)
        {
            if (token.Name == "template")
                templateDepth = token.Type == HtmlTokenType.StartTag ? templateDepth + 1 : Math.Max(0, templateDepth - 1);
            else if (token.Name == "form" && templateDepth == 0)
            {
                if (token.Type == HtmlTokenType.StartTag)
                    inheritedForms.Add(start);
                else
                    hasForm = false;
            }
        }
        if (token is not HtmlTagToken tag || token.Type != HtmlTokenType.StartTag)
            return;
        if (tag.Name == "template" && tag.Attributes.Any(a => a.Name == "shadowrootmode" && HtmlSource.Lower(a.Value) is "open" or "closed"))
            throw new HtmlTokenizerBudgetException("unsupported-declarative-shadow-root");
        var attributes = new List<HtmlAttribute>(tag.Attributes.Count);
        foreach (var attribute in tag.Attributes)
        {
            var index = attribute.Position.Index;
            if (index >= start && index < end)
                attributes.Add(input.Attribute(ref index, end));
        }
        var opening = new Opening(span, token.Name, attributes);
        openings.Add(start, opening);
        if (token.Name is "svg" or "math")
        {
            if (!foreignRoots.TryGetValue(token.Name, out var queue))
                foreignRoots.Add(token.Name, queue = new());
            queue.Enqueue(opening);
        }
    }

    private int Capture(INode node, int? parent, int depth, INodeList? fragment = null)
    {
        Check();
        if (depth > limits.MaxDepth)
            throw new HtmlTokenizerBudgetException("tree-depth-budget");
        if (nodes.Count >= limits.MaxNodes)
            throw new HtmlTokenizerBudgetException("tree-node-budget");
        var kind = node.NodeType switch
        {
            NodeType.Element => HtmlTreeNodeKind.Element,
            NodeType.Text or NodeType.CharacterData => HtmlTreeNodeKind.Text,
            NodeType.Comment => HtmlTreeNodeKind.Comment,
            NodeType.ProcessingInstruction => HtmlTreeNodeKind.ProcessingInstruction,
            NodeType.DocumentType => HtmlTreeNodeKind.Doctype,
            NodeType.DocumentFragment => HtmlTreeNodeKind.Fragment,
            _ => HtmlTreeNodeKind.Document
        };
        var element = node as IElement;
        var opening = element is null || fragment is not null ? null : Origin(element);
        var attributes = element is null || fragment is not null ? [] : Attributes(element, opening);
        var id = nodes.Count;
        var children = new List<int>();
        nodes.Add(null!);
        var text = node is IText content ? Text(content) : Array.Empty<HtmlText>();
        foreach (var child in fragment ?? node.ChildNodes)
        {
            if (child is IElement { LocalName: "form", SourceReference: { } form } && inheritedForms.Contains(form.Position.Index))
            {
                foreach (var contentNode in child.ChildNodes)
                    children.Add(Capture(contentNode, id, depth + 1));
                continue;
            }
            if (ignoredNull && child is IElement
                {
                    NamespaceUri: HtmlNamespaces.Html, FirstChild: null, SourceReference: null,
                    LocalName: "b" or "i" or "strong" or "em" or "u" or "s" or "small" or "big" or "font" or "tt" or "strike"
                })
                continue;
            children.Add(Capture(child, id, depth + 1));
        }
        int? template = fragment is null && element is IHtmlTemplateElement t ? Capture(t.Content, null, depth + 1) : null;
        nodes[id] = new(id, kind, element?.LocalName, element?.NamespaceUri, parent, children.AsReadOnly(), attributes, text, opening?.Span, template);
        return id;
    }

    private Opening? Origin(IElement element)
    {
        var index = element.SourceReference?.Position.Index ?? -1;
        if (index < 0 && element.LocalName == "br" && recoveredBreaks.TryDequeue(out var recovered))
            return recovered;
        if (element.LocalName is "svg" or "math" && foreignRoots.TryGetValue(element.LocalName, out var queue))
        {
            while (queue.TryPeek(out var candidate) && candidate.Span.Start < index)
                queue.Dequeue();
            if (queue.TryDequeue(out var opening))
                return opening;
        }
        return openings.GetValueOrDefault(index);
    }

    private IReadOnlyList<HtmlTreeAttribute> Attributes(IElement element, Opening? opening)
    {
        if (element.Attributes.Length > limits.MaxAttributesPerElement)
            throw new HtmlTokenizerBudgetException("tree-attribute-budget");
        var result = new List<HtmlTreeAttribute>(element.Attributes.Length);
        foreach (var attribute in element.Attributes)
        {
            var key = HtmlSource.Lower(attribute.Name);
            bool Matches(HtmlAttribute a) => a.Name.Value == key && a.Value.Value == attribute.Value;
            var original = opening?.Attributes.FirstOrDefault(Matches);
            if (original is null)
            {
                if (originals is null)
                {
                    originals = [];
                    foreach (var tag in openings.Values)
                        foreach (var item in tag.Attributes)
                        {
                            var identity = (tag.Name, item.Name.Value, item.Value.Value);
                            if (!originals.TryAdd(identity, item))
                                originals[identity] = null;
                        }
                }
                original = originals.GetValueOrDefault((HtmlSource.Lower(element.LocalName), key, attribute.Value));
            }
            result.Add(new(attribute.LocalName, attribute.NamespaceUri, attribute.Prefix,
                original?.Name ?? new(key, default, []), original?.Value ?? new(attribute.Value, default, [])));
        }
        return result.AsReadOnly();
    }

    private IReadOnlyList<HtmlText> Text(IText text)
    {
        var value = text.Data;
        var parent = text.ParentElement;
        var raw = parent?.NamespaceUri == HtmlNamespaces.Html && parent.LocalName is "style" or "script" or "xmp" or "iframe" or "noembed" or "noframes" or "plaintext";
        var result = new List<HtmlText>();
        var offset = 0;
        var lower = parent?.SourceReference?.Position.Index ?? -1;
        var first = nextCharacter;
        var last = characters.Count;
        while (first < last)
        {
            var middle = first + (last - first) / 2;
            if (characters[middle].Span.Start < lower)
                first = middle + 1;
            else
                last = middle;
        }
        for (var i = first; i < characters.Count && offset < value.Length; i++)
        {
            Check();
            var part = characters[i];
            if (part.Used)
                continue;
            var expected = part.Value;
            var start = part.Span.Start;
            var end = part.Span.End;
            var cdata = source.AsSpan(start, end - start).StartsWith("<![CDATA[") && end - start >= 12;
            if (cdata)
            {
                start += 9;
                end -= 3;
            }
            if (!value.AsSpan(offset).StartsWith(expected, StringComparison.Ordinal))
            {
                if (expected.StartsWith('\n') && parent?.LocalName is "textarea" or "pre" or "listing"
                    && value.AsSpan(offset).StartsWith(expected.AsSpan(1), StringComparison.Ordinal))
                {
                    expected = expected[1..];
                    start += source.AsSpan(start).StartsWith("\r\n") ? 2 : 1;
                }
                else
                    continue;
            }
            var decoded = input.Decode(start, end, raw: raw || cdata);
            if (decoded.Value != expected)
                decoded = new(expected, default, []);
            part.Used = true;
            result.Add(decoded);
            offset += expected.Length;
        }
        while (nextCharacter < characters.Count && characters[nextCharacter].Used)
            nextCharacter++;
        return offset == value.Length ? result.AsReadOnly() : [new(value, default, [])];
    }
}
