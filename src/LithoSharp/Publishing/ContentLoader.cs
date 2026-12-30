using LithoSharp.Content;
using LithoSharp.Content.Compilation;
using Syntamark;

namespace LithoSharp;

internal sealed record Heading(string Text, string Id, int Level, string? Slug = null, bool Explicit = false);
internal sealed record Directive(string Name, IReadOnlyDictionary<string, object?> Attributes);

internal sealed record GuidePage(string Path, string Title, string? Route, string Description,
    string Body, int FirstLine, IReadOnlyList<MarkdownBlock> Blocks,
    IReadOnlyDictionary<MarkdownHeadingNode, Heading> Headings, string[] Aliases, string[] Symbols)
{
    internal Dictionary<string, string>? ApiSymbols { get; init; }
    internal Dictionary<string, string[]>? ApiParameters { get; init; }
    internal IReadOnlyDictionary<int, Directive>? Directives { get; init; }
    internal IReadOnlyDictionary<string, string> OldIds { get; init; } = new Dictionary<string, string>();
    internal int FirstColumnOffset { get; init; }
    internal MarkdownSyntaxDocument? Syntax { get; init; }
    internal MarkdownDocument? Document => Syntax?.Facts;
    internal GuideSource? Source { get; init; }
    internal HtmlNode? Component { get; init; }
    internal string? MainId => Blocks.FirstOrDefault() is MarkdownHeadingNode { Level: 1 } h ? Headings[h].Id : null;

    internal IEnumerable<string> AliasIds => (Source?.AnchorAliases.Keys ?? []).Concat(OldIds.Keys);

    internal string? AliasTarget(string alias) => Source?.AnchorAliases.TryGetValue(alias, out var target) == true
        ? OldIds.GetValueOrDefault(target, target) : OldIds.GetValueOrDefault(alias);

    internal IEnumerable<string> AliasesFor(string id) => AliasIds.Where(alias => alias != id && AliasTarget(alias) == id);

    internal string Position(int offset)
    {
        var (line, column) = (Document?.Coordinates ?? new TextCoordinateIndex(Body)).GetLinePosition(offset);
        return $"{Path}({line + FirstLine - 1},{column + (line == 1 ? FirstColumnOffset : 0)})";
    }
}

internal static class ContentLoader
{
    private static readonly MarkdownParseOptions Options = MarkdownAnalysisAdapter.BodyOptionsFor(
        new MarkdownOptions { ProfileId = MarkdownOptions.DocumentationProfile });

    internal static string Fingerprint => $"{LithoMarkdownCompiler.ImplementationVersion}/{SyntamarkInfo.ParserVersion}/{Options.ProfileId}/{Options.Hash}";

    internal static FrontMatterSplit ReadHeader(string path, string text, CancellationToken token)
    {
        var split = FrontMatterSplitter.TrySplit(text, token);
        if (split.Status == FrontMatterSplitStatus.Incomplete)
        {
            var error = FrontMatterSplitter.IncompleteDiagnostic(split, text, path);
            throw new InvalidDataException($"{path}({error.Location?.Line ?? 1},{error.Location?.Column ?? 1}): {error.Id} {error.Message}");
        }
        if (split.Status == FrontMatterSplitStatus.UnterminatedFrontMatter)
            throw new InvalidDataException($"{path}({split.FailureLine},1): LMD001 Invalid YAML header.");
        return split;
    }

    internal static GuidePage? Load(string path, string text, CancellationToken token, string? explicitTitle = null, bool includeDrafts = false,
        GuideSource? definition = null)
    {
        RouteGraph.ValidatePath(path);
        var split = definition?.LinkTargets is null ? ReadHeader(path, text, token)
            : new FrontMatterSplit(FrontMatterSplitStatus.MissingFrontMatter, "", text, 0, 1);
        var body = split.Body;
        var header = text.AsSpan(0, split.BodyStartOffset);
        var firstLine = definition?.OkfBodyStartLine ?? 1 + header.Count('\n') + header.Count('\r') - header.Count("\r\n");
        var firstColumnOffset = firstLine == 1 ? split.BodyStartOffset : 0;
        var meta = Metadata(split.Yaml, path, token);
        if (meta.TryGetValue("draft", out var rawDraft))
        {
            if (!bool.TryParse(rawDraft?.ToString(), out var draft))
                throw new InvalidDataException($"{path}: draft must be true or false.");
            if (draft && !includeDrafts)
                return null;
        }
        var syntax = MarkdownParser.ParseWithSyntax(body, "lithosharp", path, options: Options, cancellationToken: token);
        if (MarkdownAnalysisAdapter.IncompleteDiagnostic(syntax.Facts, path, firstLine) is { } failure)
            throw new InvalidDataException($"{path}({failure.Location?.Line ?? firstLine},{(failure.Location?.Column ?? 1) + (failure.Location?.Line == 1 ? firstColumnOffset : 0)}): {failure.Id} {failure.Message}");
        if (syntax.Root is null)
            throw new InvalidDataException($"{path}({firstLine},1): LSM013 Markdown syntax is unavailable.");
        var blocks = syntax.Root.Children as IReadOnlyList<MarkdownBlock> ?? syntax.Root.Children.Cast<MarkdownBlock>().ToArray();
        var headings = new Dictionary<MarkdownHeadingNode, Heading>(ReferenceEqualityComparer.Instance);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (node, fact) in LithoMarkdownCompiler.HeadingFacts(blocks, syntax.Facts))
        {
            var level = definition?.OkfBodyStartLine is not null && fact.RawLevel == 1 && !ReferenceEquals(node, blocks[0]) ? 2 : fact.RawLevel;
            headings.Add(node, CreateHeading(fact.Text.Text ?? string.Empty, level, ids, MarkdownAnalysisAdapter.HeadingId(fact, syntax.Facts)));
        }
        var aliases = HeadingAliases(headings.Values);
        var first = blocks.FirstOrDefault() as MarkdownHeadingNode;
        var pageTitle = definition?.Title ?? explicitTitle ?? Scalar(meta, "title", path)
            ?? (first?.Level == 1 ? headings[first].Text : System.IO.Path.GetFileNameWithoutExtension(path));
        if (string.IsNullOrWhiteSpace(pageTitle))
            throw new InvalidDataException($"{path}: Empty title.");
        var symbols = meta.GetValueOrDefault("sharpdeps") switch
        {
            IReadOnlyDictionary<string, object?> sharp => Strings(sharp, "symbols", path),
            null => Strings(meta, "sharpdeps.symbols", path),
            _ => throw new InvalidDataException($"{path}: sharpdeps must be a mapping.")
        };
        if (definition?.Symbols.Count > 0)
            symbols = [.. symbols.Concat(definition.Symbols).Distinct(StringComparer.Ordinal)];
        return new(path, pageTitle, definition?.Route ?? Scalar(meta, "route", path), definition?.Description ?? Scalar(meta, "description", path)
            ?? Scalar(meta, "summary", path) ?? "", body, firstLine, blocks, headings, Strings(meta, "aliases", path), symbols)
        {
            Source = definition,
            OldIds = aliases,
            FirstColumnOffset = firstColumnOffset,
            Syntax = syntax,
            Directives = syntax.Facts.Directives.Count == 0 ? null : Components(syntax.Root, path)
        };
    }

    private static Dictionary<int, Directive> Components(MarkdownSyntaxNode root, string path)
    {
        var items = new Dictionary<int, Directive>();
        var pending = new Stack<MarkdownSyntaxNode>();
        pending.Push(root);
        while (pending.TryPop(out var node))
        {
            if (node.Directive is { Name: "component" } directive && node.RawSpan is { } span)
            {
                if (!directive.IsComplete)
                    throw new InvalidDataException($"{path}: Incomplete component.");
                var attributes = directive.Attributes.ToDictionary(a => a.Name, a => (object?)a.Value?.Text);
                if (!attributes.Remove("name", out var key) || key is not string name)
                    throw new InvalidDataException($"{path}: Component name is required.");
                items.Add(span.Start, new(name, attributes));
            }
            else
                foreach (var child in node.Children)
                    pending.Push(child);
        }
        return items;
    }

    internal static bool HasLeadingH1(MarkdownAnalysisResult? analysis) =>
        analysis?.Blocks?.FirstOrDefault() is MarkdownHeadingNode { Level: 1 };

    internal static IEnumerable<string> LegacyHeadingIds(IEnumerable<Heading> headings) => HeadingAliases(headings).Keys;

    internal static Dictionary<string, string> HeadingAliases(IEnumerable<Heading> headings)
    {
        var canonical = headings.Select(h => h.Id).ToHashSet(StringComparer.Ordinal);
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        var oldSlugs = new Dictionary<string, int>(StringComparer.Ordinal);
        var oldIds = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var heading in headings)
        {
            var legacy = LegacySlug(heading.Text);
            Add(Unique(oldSlugs, legacy), heading.Id);
            Add(Unique(oldIds, heading.Explicit
                ? heading.Id : heading.Text.All(char.IsAscii) ? legacy : AnchorId(heading.Text)), heading.Id);
            if (heading.Slug is { Length: > 0 } slug)
                Add(slug, heading.Id);
        }
        return aliases;

        void Add(string alias, string id)
        {
            if (!canonical.Contains(alias))
                aliases.TryAdd(alias, id);
        }

        static string Unique(Dictionary<string, int> used, string root)
        {
            if (used.TryAdd(root, 1))
                return root;
            string next;
            do
                next = $"{root}-{used[root]++}";
            while (!used.TryAdd(next, 1));
            return next;
        }
    }

    private static string LegacySlug(string text)
    {
        var slug = new System.Text.StringBuilder();
        var separator = '\0';
        foreach (var c in text.Normalize(System.Text.NormalizationForm.FormD))
        {
            if (c == '.')
                separator = '.';
            else if (c == '-' || char.IsWhiteSpace(c))
                separator = separator == '.' ? '.' : '-';
            else if (char.IsAsciiLetterOrDigit(c) || c == '_')
            {
                if (slug.Length != 0 && separator != '\0')
                    slug.Append(separator);
                slug.Append(char.ToLowerInvariant(c));
                separator = '\0';
            }
        }
        var start = 0;
        while (start < slug.Length && char.IsAsciiDigit(slug[start]))
            start++;
        return start == slug.Length ? "section" : slug.ToString(start, slug.Length - start);
    }

    internal static Heading CreateHeading(string title, int level, HashSet<string> ids, string? slug = null)
    {
        var suffix = title.LastIndexOf(" {#", StringComparison.Ordinal);
        if (suffix >= 0 && title.EndsWith('}'))
        {
            var custom = title[(suffix + 3)..^1];
            if (custom.Length == 0 || custom.Any(char.IsWhiteSpace) || !ids.Add(custom))
                throw new InvalidDataException($"Invalid or duplicate heading ID '{custom}'.");
            return new(title[..suffix], custom, level, slug, true);
        }
        var root = string.IsNullOrEmpty(slug) ? AnchorId(title) : slug;
        var id = root;
        for (var n = 1; !ids.Add(id); n++)
            id = $"{root}-{n}";
        return new(title, id, level, slug);
    }

    internal static string AnchorId(string title)
    {
        if (title.All(char.IsAscii))
            return MarkdownSlug.Slugify(title) is { Length: > 0 } ascii ? ascii : "section";
        var id = new System.Text.StringBuilder();
        foreach (var rune in title.Normalize().EnumerateRunes())
        {
            if (System.Text.Rune.IsLetterOrDigit(rune) || rune.Value is '_' or '-' or '.')
                id.Append(System.Text.Rune.ToLowerInvariant(rune));
            else if (System.Text.Rune.IsWhiteSpace(rune) && id.Length > 0 && id[^1] != '-')
                id.Append('-');
        }
        var result = id.ToString().Trim('-', '.');
        return result.Length == 0 ? "section" : result;
    }

    internal static IReadOnlyDictionary<string, object?> Metadata(string yaml, string path, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(yaml))
            return new Dictionary<string, object?>();
        var parsed = MarkdownContentCollectionLoader<string>.ParseYaml(yaml, path, 2, token);
        if (!parsed.IsSuccess)
            throw new InvalidDataException(string.Join("\n", parsed.Diagnostics.Select(d =>
                $"{path}({d.Location?.Line},{d.Location?.Column}): {d.Id} {d.Message}")));
        return ContentValues.FromYaml(parsed.Value!);
    }

    private static string? Scalar(IReadOnlyDictionary<string, object?> meta, string name, string path) =>
        meta.GetValueOrDefault(name) switch
        {
            null => null,
            string value => value,
            _ => throw new InvalidDataException($"{path}: {name} must be a string.")
        };

    private static string[] Strings(IReadOnlyDictionary<string, object?> meta, string name, string path) =>
        meta.GetValueOrDefault(name) switch
        {
            null => [],
            string item when !string.IsNullOrWhiteSpace(item) => [item],
            IReadOnlyList<object?> items when items.All(i => i is string s && !string.IsNullOrWhiteSpace(s)) => items.Cast<string>().ToArray(),
            _ => throw new InvalidDataException($"{path}: {name} must contain strings.")
        };
}
