using System.Text.Json;
using LithoSharp.Searching;

namespace LithoSharp.Tests;

public sealed class SectionSearchTests
{
    [Test]
    public async Task LargeSitesKeepStaticNavigationAndPlainCodeInMirrorsAndSearch()
    {
        using var work = new TemporaryWorkspace();
        var content = Directory.CreateDirectory(Path.Combine(work.Root, "content"));
        var config = Path.Combine(work.Root, "lithosharp.json");
        File.WriteAllText(config, """{"site":{"baseUrl":"https://example.org/docs/"}}""");
        foreach (var name in new[] { "a", "b" })
        {
            var group = content.CreateSubdirectory(name);
            for (var i = 0; i < 51; i++)
                File.WriteAllText(Path.Combine(group.FullName, $"{i:D2}.md"), $"# Guide {name} {i}\n\n~~~cs\nvar n = 42;\n~~~");
        }
        File.WriteAllText(Path.Combine(content.FullName, "a", "01.md"),
            "# Example\n\n~~~cs {1,3-4}\nvar n = 42;\nvar s = \"<script>\";\nreturn n;\n~~~");
        var output = (await new SiteBuild(preview: true).RunAsync(new(config), default)).Preview!;
        var nav = output.Single(pair => pair.Key.StartsWith("assets/nav-", StringComparison.Ordinal));
        using var entries = JsonDocument.Parse(nav.Value);
        await Assert.That(entries.RootElement.EnumerateObject().Sum(p => p.Value.GetArrayLength())).IsEqualTo(102);
        var html = System.Text.Encoding.UTF8.GetString(output["a/01.html"]);
        await Assert.That(html).Contains("data-nav-src=\"/docs/" + nav.Key + "\"");
        await Assert.That(html).Contains("/docs/a/50.html");
        await Assert.That(html).DoesNotContain("/docs/b/50.html");
        await Assert.That(html).Contains("class=\"docs-pager\"");
        await Assert.That(html).Contains("rel=\"prev\"");
        await Assert.That(html).Contains("rel=\"next\"");
        await Assert.That(html).Contains("class=\"ls-tok-kw\">var</span>");
        await Assert.That(html.Split("ls-code-line is-highlighted").Length).IsEqualTo(3);
        await Assert.That(html).Contains("&lt;script&gt;");
        var mirror = System.Text.Encoding.UTF8.GetString(output["a/01.md"]);
        await Assert.That(mirror).Contains("var s = \"<script>\";");
        await Assert.That(mirror).DoesNotContain("<span");
        using var gzip = new System.IO.Compression.GZipStream(new MemoryStream(output["search/s0.bin"]), System.IO.Compression.CompressionMode.Decompress);
        using var rows = JsonDocument.Parse(gzip);
        var body = rows.RootElement.EnumerateArray().Single(row => row[0].GetString()!.StartsWith("/docs/a/01.html#", StringComparison.Ordinal))[3].GetString();
        await Assert.That(body).Contains("var n = 42;");
        await Assert.That(body).DoesNotContain("<span");
    }

    [Test]
    public async Task SmallIndexPreservesSymbolsAndIndexesTheFullBodyBeyondTheExcerpt()
    {
        var prefix = new string('あ', 178);
        var section = new SearchSection("/guide.html#保存", "配信ガイド", "レイアウトを作る",
            prefix + "👨‍👩‍👧‍👦 ＣＳＶ の新規登録 Ｃ＃ .NET @page --filter-class IPAddress");
        var files = SearchIndexer.Build([section], 1);
        using var index = JsonDocument.Parse(files.Single().Value);
        var terms = index.RootElement.GetProperty("terms");
        foreach (var token in new[] { "レイ", "イア", "アウ", "ウト", "csv", "登録", "c#", ".net", "@page", "--filter-class", "ip", "address" })
            await Assert.That(terms.TryGetProperty(token, out _)).IsTrue();
        var entry = index.RootElement.GetProperty("entries")[0];
        await Assert.That(entry[0].GetString()).IsEqualTo(section.Url);
        await Assert.That(entry[3].GetString()).IsEqualTo(prefix + "…");
    }

    [Test]
    [Arguments("説明")]
    [Arguments("😀")]
    [Arguments("e\u0301")]
    [Arguments("👨‍👩‍👧‍👦")]
    public async Task ExcerptsOnlySplitBetweenTextElements(string element)
    {
        var original = string.Concat(Enumerable.Repeat(element, 200));
        var files = SearchIndexer.Build([new("/guide#section", "Guide", "Section", original)], 1);
        using var index = JsonDocument.Parse(files.Single().Value);
        var excerpt = index.RootElement.GetProperty("entries")[0][3].GetString()!;
        await Assert.That(excerpt.Length <= 180).IsTrue();
        await Assert.That(excerpt.EndsWith('…')).IsTrue();
        await Assert.That(original.StartsWith(excerpt[..^1], StringComparison.Ordinal)).IsTrue();
        await Assert.That(System.Globalization.StringInfo.ParseCombiningCharacters(original)).Contains(excerpt.Length - 1);
    }

    [Test]
    [Arguments(100)]
    [Arguments(101)]
    public async Task EditsInsertionsAndRemovalsProduceTheSameFilesAsAFreshBuild(int pages)
    {
        var sections = Enumerable.Range(0, pages)
            .Select(id => new SearchSection($"/{id}.html#usage", $"Guide {id}", "使い方", $"例 {id}"))
            .ToArray();
        using var workspace = new TemporaryWorkspace();
        var cache = Path.Combine(workspace.Root, "index.json");
        var session = new SearchSession();
        new SearchSession().Build(sections, pages, cache);
        var first = session.Build(sections, pages);
        await Assert.That(first.Count == 1).IsEqualTo(pages <= 100);

        sections[0] = sections[0] with { Url = "/one.html#使い方", Text = "CSV形式" };
        sections[3] = sections[3] with { Heading = "CSV" };
        sections[15] = sections[15] with { Text = "CSV形式" };
        await Check(sections, pages);
        await Check(sections[1..], pages - 1);
        await Check([.. sections, new("/3.html#api", "Guide 3", "API", "CSV形式")], pages);

        async Task Check(SearchSection[] current, int count)
        {
            var edited = session.Build(current.Reverse().ToArray(), count);
            var cold = new SearchSession().Build(current, count, cache, BuildCacheStore.Read(cache, SiteJson.Default.SearchSnapshot));
            var fresh = SearchIndexer.Build(current, count);
            await Assert.That(cold.Count).IsEqualTo(fresh.Count);
            await Assert.That(edited.Count).IsEqualTo(fresh.Count);
            foreach (var (name, bytes) in fresh)
            {
                await Assert.That(edited[name].AsSpan().SequenceEqual(bytes)).IsTrue();
                await Assert.That(cold[name].AsSpan().SequenceEqual(bytes)).IsTrue();
            }
        }
    }
}
