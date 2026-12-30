using System.Text;
using LithoSharp.Content;
using LithoSharp.Documentation;
using LithoSharp.Inspection;
using LithoSharp.Internal;
using LithoSharp.OpenKnowledge;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Syntamark;

namespace LithoSharp.Tool;

internal static partial class ApiDiffCommand
{
    private static async Task<Impact[]> FindImpactsAsync(DocumentationProject site, IReadOnlyList<ApiChange> changes,
        Dictionary<string, ApiMember> members, ApiSnapshot before, ApiSnapshot after, CancellationToken token)
    {
        if (changes.Count == 0)
            return [];
        var affected = changes.ToLookup(c => c.Id, StringComparer.Ordinal);
        var locale = site.Site.Site.Language;
        DocumentKey Key(string id) => new("api", "current", locale, id);
        var selected = affected.ToDictionary(g => Key(g.Key), g => (IReadOnlyList<ApiChange>)g.ToArray());
        var pages = affected.Select(g => new DocumentPage(Key(g.Key), "api.xml", new() { Title = members[g.Key].Title },
            ApiReferenceSite.RouteFor("api", g.Key)));
        var catalog = new DocumentCatalog(pages);
        var hash = "sha256:" + AtomicPublisher.Hash(Encoding.UTF8.GetBytes(string.Join('\n', affected.Select(g => g.Key))));
        var aliases = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var published = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var id in members.Keys)
        {
            Alias(id, id);
            Alias(id[2..], id);
            var group = before.Groups.GetValueOrDefault(id) ?? after.Groups.GetValueOrDefault(id);
            if (group is not null)
            {
                GroupAliases(group);
                var shortName = ApiProject.WithoutArity(group);
                if (shortName != group)
                    GroupAliases(shortName);

                void GroupAliases(string name)
                {
                    Alias(name, id);
                    Alias(id[..2] + name, id);
                    var parts = name.Split('.');
                    Alias(parts[^1], id);
                    if (parts.Length > 1)
                        Alias(string.Join('.', parts[^2..]), id);
                }
            }
            if (!affected.Contains(id))
                continue;
            var source = group is null ? OpenApiPage.Create(members[id]).Path : "api/" + ApiProject.PageFileName(group);
            var url = RouteGraph.RouteFor(site.Site, source, null).PublicPath;
            if (!published.TryGetValue(url, out var urls))
                published.Add(url, urls = []);
            urls.Add(id);
        }
        var result = new HashSet<Impact>();
        await foreach (var (path, text, route, headerLength, symbols, syntax, sourceOffset) in Documents())
        {
            var project = ProjectInspectionSnapshot.Create("api-diff", 1, "docs", "markdown", "document", "current", locale,
                [new(path, route, "api-diff", "docs", "current", locale, DocumentPublicationState.Published)])
                .WithMarkdownProfile(MarkdownOptions.DocumentationProfile)
                .WithSemantics(hash, new(catalog, [], true), new Dictionary<string, DocumentSemanticRuleSet>());
            var document = new DocumentReferenceDocument(Path.Combine(site.Root, path), syntax, 1, path);
            var snapshot = new DocumentReferenceSnapshot(project, [document], catalogComplete: true, cancellationToken: token);
            var coordinates = sourceOffset == 0 ? syntax.Facts.Coordinates : new TextCoordinateIndex(text);
            foreach (var impact in snapshot.FindApiImpacts(selected, [], token).Impacts)
                Add(impact.Api.Id, sourceOffset + impact.Location.Start);
            var header = text.AsSpan(0, headerLength);
            var key = Math.Max(0, header.IndexOf("sharpdeps", StringComparison.Ordinal));
            foreach (var symbol in symbols)
            {
                var offset = header[key..].IndexOf(symbol, StringComparison.Ordinal);
                Match(symbol, offset < 0 ? key : key + offset);
            }
            foreach (var inline in syntax.Root!.DescendantsAndSelf(token).OfType<MarkdownCodeSpanNode>())
                Match(inline.Code, sourceOffset + inline.Span.Start);
            var origin = new Uri(site.Site.BaseUri, route);
            foreach (var link in syntax.Facts.Links)
                if (!link.Image && link.Kind != MarkdownLinkKind.ReferenceDefinition && link.Target is { } target
                    && Uri.TryCreate(origin, target, out var uri) && uri.Authority == origin.Authority
                    && published.TryGetValue(uri.AbsolutePath, out var ids))
                    foreach (var id in ids)
                        if (uri.Fragment.Length == 0 || uri.Fragment == "#signature-" + ApiProject.SymbolHash(id))
                            Add(id, sourceOffset + link.RawSpan.Start);
            foreach (var fence in syntax.Facts.Fences)
            {
                if (before.Compilation is null || !fence.Closed || !CompilerBridge.VerifyHeader().IsMatch(fence.Info ?? ""))
                    continue;
                var snippet = site.ResolveSnippet(path, fence.Info ?? "", fence.Content.Text ?? "");
                var tree = CSharpSyntaxTree.ParseText(snippet.Code ?? "", cancellationToken: token);
                var offset = snippet.Line == 1 || snippet.File is not null ? 0 :
                    Microsoft.CodeAnalysis.Text.SourceText.From(fence.Content.Text ?? "").Lines[snippet.Line - 1].Start;
                foreach (var compilation in new[] { before.Compilation, after.Compilation }.OfType<CSharpCompilation>())
                {
                    var model = compilation.AddSyntaxTrees(tree).GetSemanticModel(tree);
                    foreach (var node in tree.GetRoot(token).DescendantNodes().Where(n => n is SimpleNameSyntax or ObjectCreationExpressionSyntax))
                    {
                        var symbol = model.GetSymbolInfo(node, token).Symbol;
                        if (symbol is IMethodSymbol { ReducedFrom: { } method })
                            symbol = method;
                        if (symbol?.OriginalDefinition.GetDocumentationCommentId() is not { } id || !affected.Contains(id))
                            continue;
                        if (snippet.File is not null)
                            Add(id, sourceOffset + fence.RawSpan.Start);
                        else
                        {
                            var locations = fence.MapContentSpan(new(offset + node.SpanStart, node.Span.Length)).RawFragments;
                            Add(id, sourceOffset + (locations.Count == 0 ? fence.RawSpan.Start : locations[0].Start));
                        }
                    }
                }
            }

            void Match(string value, int offset)
            {
                if (affected.Contains(value))
                    Add(value, offset);
                else if (aliases.TryGetValue(value, out var ids) && (ids.Count == 1 || ids
                    .Select(id => before.Groups.GetValueOrDefault(id) ?? after.Groups.GetValueOrDefault(id) ?? id)
                    .Distinct(StringComparer.Ordinal).Count() == 1))
                    foreach (var id in ids)
                        Add(id, offset);
            }

            void Add(string id, int offset)
            {
                var (line, column) = coordinates.GetLinePosition(offset);
                foreach (var change in affected[id])
                    result.Add(new(path, line, column, id, change.Kind));
            }
        }
        return result.OrderBy(i => i.Path, StringComparer.Ordinal).ThenBy(i => i.Line).ThenBy(i => i.Column)
            .ThenBy(i => i.Id, StringComparer.Ordinal).ThenBy(i => i.Kind, StringComparer.Ordinal).ToArray();

        async IAsyncEnumerable<(string Path, string Text, string Route, int HeaderLength, IReadOnlyList<string> Symbols,
            MarkdownSyntaxDocument Syntax, int SourceOffset)> Documents()
        {
            var content = Path.GetFullPath(site.Site.ContentDir, site.Root);
            foreach (var (path, text) in site.Documents(token))
            {
                var relative = Path.GetRelativePath(content, Path.Combine(site.Root, path)).Replace('\\', '/');
                if (ContentLoader.Load(relative, text, token) is { } page)
                    yield return (path, text, RouteGraph.RouteFor(site.Site, relative, page.Route).PublicPath,
                        text.Length - page.Body.Length, page.Symbols, page.Syntax!, text.Length - page.Body.Length);
            }
            foreach (var mount in site.Site.Bundles)
            {
                var directory = mount.DirectoryFor(site.Root);
                var bundle = await OkfBundle.ReadAsync(directory, new() { BaseUrl = site.Site.Site.BaseUrl }, token);
                token.ThrowIfCancellationRequested();
                foreach (var note in bundle.PublishedDocuments(mount))
                {
                    var path = Path.GetRelativePath(site.Root, Path.Combine(directory, note.Path)).Replace('\\', '/');
                    var route = RouteGraph.RouteFor(site.Site, mount.RoutePrefix + "/" + note.Path, null);
                    var analysis = note.Syntax!.Analysis;
                    yield return (path, note.RawText!, route.PublicPath, analysis.BodySpan!.Value.Start,
                        note.Metadata?.SharpDepsSymbols ?? [], new MarkdownSyntaxDocument(analysis.Document, analysis.Root), 0);
                }
            }
        }

        void Alias(string name, string id)
        {
            if (!aliases.TryGetValue(name, out var names))
                aliases.Add(name, names = new(StringComparer.Ordinal));
            names.Add(id);
        }
    }
}
