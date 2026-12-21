using System.Text.Json;
using LithoSharp.HtmlParsing;

namespace LithoSharp.Tests;

public sealed partial class ExternalHtmlTests
{
    [Test]
    public async Task ObservationCorpus_PreservesSelectedTreesInDocumentAndFragmentModes()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "HtmlObservation", "html-observation-corpus-v1.json");
        using var corpus = JsonDocument.Parse(await File.ReadAllTextAsync(path));
        var count = 0;
        foreach (var item in corpus.RootElement.GetProperty("cases").EnumerateArray())
        {
            var raw = item.GetProperty("html").GetString()!;
            var options = new HtmlTreeOptions(item.GetProperty("scripting").GetBoolean(),
                item.GetProperty("mode").GetString() == "fragment" ? new(item.GetProperty("context").GetString()!) : null);
            var tree = Parse(raw, options);
            try
            {
                await Assert.That(tree.Status).IsEqualTo(HtmlTokenizationStatus.Complete);
                await CompareQueries(tree, item.GetProperty("queries"), tree.Root);
                if (item.TryGetProperty("templateContentQueries", out var contentQueries))
                {
                    var template = tree.Elements().Single(n => n.Name == "template");
                    await Assert.That(template.Children.Count).IsEqualTo(0);
                    await CompareQueries(tree, contentQueries, template.TemplateContent!.Value);
                }
                if (item.TryGetProperty("fragmentRootNames", out var roots))
                    await Assert.That(string.Join(",", tree.Nodes[tree.Root].Children.Select(id => tree.Nodes[id].Name!.ToUpperInvariant())))
                        .IsEqualTo(string.Join(",", roots.EnumerateArray().Select(n => n.GetString())));
                await CheckLinksAndSpans(tree, raw.Length);
            }
            catch (Exception error)
            {
                throw new InvalidOperationException($"Observation {item.GetProperty("id").GetString()}.", error);
            }
            count++;
        }
        await Assert.That(count).IsEqualTo(12);
    }

    private static bool FixtureMatches(HtmlTreeNode node, string selector) => selector.Split(',').Any(term =>
        term.StartsWith('#') ? node.Attributes.Any(a => a.Name == "id" && a.Value.Value == term[1..]) :
        term.EndsWith("[id]", StringComparison.Ordinal) ? (term.Length == 4 || node.Name == term[..^4]) && node.Attributes.Any(a => a.Name == "id") :
        node.Name == term);

    private static async Task CompareQueries(CompactHtmlTree tree, JsonElement queries, int root)
    {
        foreach (var query in queries.EnumerateArray())
        {
            var actual = tree.Elements(root).Where(n => FixtureMatches(n, query.GetProperty("selector").GetString()!)).ToArray();
            var expected = query.GetProperty("elements").EnumerateArray().ToArray();
            await Assert.That(actual.Length).IsEqualTo(expected.Length);
            for (var i = 0; i < expected.Length; i++)
            {
                var node = actual[i];
                var baseline = expected[i];
                await Assert.That(node.Name).IsEqualTo(baseline.GetProperty("name").GetString());
                await Assert.That(node.Namespace).IsEqualTo(baseline.GetProperty("namespace").GetString());
                await Assert.That(node.Parent is int parent ? tree.Nodes[parent].Name : null).IsEqualTo(baseline.GetProperty("parent").GetString());
                await Assert.That(tree.TextContent(node.Id)).IsEqualTo(baseline.GetProperty("text").GetString());
                var attributes = baseline.GetProperty("attributes").EnumerateArray().ToArray();
                await Assert.That(node.Attributes.Count).IsEqualTo(attributes.Length);
                for (var a = 0; a < attributes.Length; a++)
                {
                    await Assert.That(node.Attributes[a].Name).IsEqualTo(attributes[a].GetProperty("name").GetString());
                    await Assert.That(node.Attributes[a].Value.Value).IsEqualTo(attributes[a].GetProperty("value").GetString());
                }
                var source = baseline.GetProperty("source");
                if (source.ValueKind == JsonValueKind.Object)
                {
                    var index = source.GetProperty("oracleIndex").GetInt32();
                    await Assert.That(node.Source?.Start).IsEqualTo(index < 0 ? (int?)null : index);
                }
                else if (node.Namespace == HtmlNamespaces.Html)
                    await Assert.That(node.Source is null).IsTrue();
            }
        }
    }
}
