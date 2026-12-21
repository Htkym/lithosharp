using LithoSharp.Content;
using LithoSharp.Content.Compilation;
using Syntamark.Compilation;

namespace LithoSharp;

internal sealed record Heading(string Text, string Id, int Level);
internal sealed record Directive(string Name, IReadOnlyDictionary<string, object?> Attributes);

internal sealed record GuidePage(string Path, string Title, string? Route, string Description,
    string Body, int FirstLine, IReadOnlyList<LithoBlock> Blocks,
    IReadOnlyDictionary<LithoHeading, Heading> Headings, string[] Aliases, string[] Symbols)
{
    internal Dictionary<string, string>? ApiSymbols { get; init; }
    internal IReadOnlyDictionary<int, Directive>? Directives { get; init; }
    internal IReadOnlyDictionary<string, string> OldIds { get; init; } = new Dictionary<string, string>();
    internal GuideSource? Source { get; init; }
    internal HtmlNode? Component { get; init; }
    internal string? MainId => Blocks.FirstOrDefault() is LithoHeading { Level: 1 } h ? Headings[h].Id : null;

    internal string Position(int offset)
    {
        var (line, column) = new SourceText(Body).GetLineAndColumn(offset);
        return $"{Path}({line + FirstLine - 1},{column})";
    }
}

internal static class ContentLoader
{
    private static readonly MdOptions Options = MarkdownAnalysisAdapter.BodyOptionsFor(
        new MarkdownOptions { ProfileId = MarkdownOptions.DocumentationProfile });

    internal static GuidePage? Load(string path, string text, CancellationToken token, string? explicitTitle = null)
    {
        RouteGraph.ValidatePath(path);
        var split = FrontMatterSplitter.TrySplit(text, token);
        if (split.Status is FrontMatterSplitStatus.UnterminatedFrontMatter or FrontMatterSplitStatus.Incomplete)
            throw new InvalidDataException($"{path}({split.FailureLine},1): LMD001 Invalid YAML header.");
        var body = split.Status == FrontMatterSplitStatus.MissingFrontMatter ? text : split.Body;
        var firstLine = text.AsSpan(0, split.BodyStartOffset).Count('\n') + 1;
        var meta = Metadata(split.Yaml, path, token);
        if (meta.TryGetValue("draft", out var rawDraft))
        {
            if (!bool.TryParse(rawDraft?.ToString(), out var draft))
                throw new InvalidDataException($"{path}: draft must be true or false.");
            if (draft)
                return null;
        }
        var parts = body.Contains(":::component", StringComparison.Ordinal) ? MdAnalysisParts.Syntax : MdAnalysisParts.None;
        var analysis = MarkdownAnalysisAdapter.AnalyzeBody(body, path, Options, parts, token);
        if (MarkdownAnalysisAdapter.IncompleteDiagnostic(analysis, path, firstLine) is { } failure)
            throw new InvalidDataException($"{path}({firstLine},1): {failure.Id} {failure.Message}");
        var blocks = analysis.Blocks ?? [];
        var headings = new Dictionary<LithoHeading, Heading>(ReferenceEqualityComparer.Instance);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var h in LithoMarkdownCompiler.WalkHeadings(blocks))
        {
            var title = MarkdownAnalysisAdapter.HeadingText(h, MarkdownOptions.DocumentationProfile, token);
            headings.Add(h, CreateHeading(title, h.Level, ids));
        }
        var originals = LegacyHeadingIds(headings.Values);
        var aliases = new Dictionary<string, string>();
        var index = 0;
        foreach (var heading in headings.Values)
        {
            var old = originals[index++];
            if (!ids.Contains(old))
                aliases.Add(old, heading.Id);
        }
        var first = blocks.FirstOrDefault() as LithoHeading;
        var pageTitle = explicitTitle ?? Scalar(meta, "title", path)
            ?? (first?.Level == 1 ? headings[first].Text : System.IO.Path.GetFileNameWithoutExtension(path));
        if (string.IsNullOrWhiteSpace(pageTitle))
            throw new InvalidDataException($"{path}: Empty title.");
        var symbols = meta.GetValueOrDefault("sharpdeps") switch
        {
            IReadOnlyDictionary<string, object?> sharp => Strings(sharp, "symbols", path),
            null => Strings(meta, "sharpdeps.symbols", path),
            _ => throw new InvalidDataException($"{path}: sharpdeps must be a mapping.")
        };
        return new(path, pageTitle, Scalar(meta, "route", path), Scalar(meta, "description", path)
            ?? Scalar(meta, "summary", path) ?? "", body, firstLine, blocks, headings, Strings(meta, "aliases", path), symbols)
        {
            OldIds = aliases,
            Directives = analysis.Root is null ? null : Components(analysis.Root, path)
        };
    }

    private static Dictionary<int, Directive> Components(MdSyntaxNode root, string path)
    {
        var items = new Dictionary<int, Directive>();
        var pending = new Stack<MdSyntaxNode>();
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

    internal static bool HasLeadingH1(MdAnalysisResult? analysis) =>
        analysis?.Blocks?.FirstOrDefault() is LithoHeading { Level: 1 };

    internal static IReadOnlyList<string> LegacyHeadingIds(IEnumerable<Heading> headings) =>
        LithoSlug.Assign(headings.Select(heading => heading.Text).ToArray());

    internal static Heading CreateHeading(string title, int level, HashSet<string> ids)
    {
        var suffix = title.LastIndexOf(" {#", StringComparison.Ordinal);
        if (suffix >= 0 && title.EndsWith('}'))
        {
            var custom = title[(suffix + 3)..^1];
            if (custom.Length == 0 || custom.Any(char.IsWhiteSpace) || !ids.Add(custom))
                throw new InvalidDataException($"Invalid or duplicate heading ID '{custom}'.");
            return new(title[..suffix], custom, level);
        }
        var root = AnchorId(title);
        var id = root;
        for (var n = 1; !ids.Add(id); n++)
            id = $"{root}-{n}";
        return new(title, id, level);
    }

    internal static string AnchorId(string title)
    {
        if (title.All(char.IsAscii))
            return LithoSlug.Slugify(title);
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
