using System.Text.Json;
using LithoSharp.Searching;

namespace LithoSharp.Tests;

public sealed class SectionSearchTests
{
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
        var session = new SearchSession();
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
            var fresh = SearchIndexer.Build(current, count);
            await Assert.That(edited.Count).IsEqualTo(fresh.Count);
            foreach (var (name, bytes) in fresh)
                await Assert.That(edited[name].AsSpan().SequenceEqual(bytes)).IsTrue();
        }
    }
}
