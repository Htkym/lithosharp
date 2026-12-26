using Syntamark;

namespace LithoSharp;

internal interface IBatchMarkdownRenderer : IMarkdownRenderer, IAsyncDisposable
{
    IReadOnlyDictionary<string, string> Inputs { get; }

    Task<IReadOnlyDictionary<string, HtmlNode>> RenderBatchAsync(
        string root, IReadOnlyDictionary<string, string> pages, CancellationToken token);
}

internal static class MarkdownRendering
{
    internal static async Task RenderAsync(IMarkdownRenderer? renderer, string root, string content,
        bool stripLeadingH1, List<GuidePage> active, CancellationToken token)
    {
        Dictionary<string, string>? bodies = null;
        Dictionary<string, int>? positions = null;
        for (var i = 0; i < active.Count; i++)
        {
            var page = active[i];
            if (!page.Path.EndsWith(".mdx", StringComparison.OrdinalIgnoreCase))
                continue;
            token.ThrowIfCancellationRequested();
            if (renderer is null)
                throw new InvalidDataException($"{page.Path}: Configure the MDX renderer.");
            var path = Path.GetFullPath(page.Path, content);
            var body = WithoutLeadingHeading(page, stripLeadingH1);
            if (renderer is IBatchMarkdownRenderer)
            {
                (bodies ??= new(StringComparer.Ordinal)).Add(path, body);
                (positions ??= new(StringComparer.Ordinal)).Add(path, i);
            }
            else
            {
                var tree = await renderer.RenderAsync(root, path, body, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                active[i] = page with { Component = tree };
            }
        }
        if (renderer is not IBatchMarkdownRenderer batch || bodies is null)
            return;
        var rendered = await batch.RenderBatchAsync(root, bodies, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (rendered.Count != bodies.Count)
            throw new InvalidDataException("Incomplete MDX response.");
        foreach (var (path, index) in positions!)
        {
            if (!rendered.TryGetValue(path, out var tree))
                throw new InvalidDataException($"{active[index].Path}: Missing rendered MDX page.");
            active[index] = active[index] with { Component = tree };
        }
    }

    private static string WithoutLeadingHeading(GuidePage page, bool stripLeadingH1)
    {
        if (page.MainId is null || !stripLeadingH1 && page.Headings[(MarkdownHeadingNode)page.Blocks[0]].Text != page.Title)
            return page.Body;
        var span = page.Blocks[0].Span;
        var chars = page.Body.ToCharArray();
        for (var n = span.Start; n < span.Start + span.Length; n++)
            if (!char.IsWhiteSpace(chars[n]))
                chars[n] = ' ';
        return new string(chars);
    }
}
