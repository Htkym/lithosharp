using System.Text.Json;
using LithoSharp.HtmlParsing;

namespace LithoSharp.Tests;

public sealed class HtmlSourceTests
{
    [Test]
    public async Task LiteralAndExternalReferencesRespectAttributeAmbiguityAndNumericRecovery()
    {
        foreach (var (source, text, attribute) in new[]
        {
            ("&notit;", "¬it;", "&notit;"),
            ("&amp=", "&=", "&amp="),
            ("&NotEqualTilde;", "≂̸", "≂̸"),
            ("&#x80;&#0;&#xD800;&#1114112;", "€���", "€���"),
            ("&#13;&#xFDD0;&#xFFFF;", "\r\uFDD0\uFFFF", "\r\uFDD0\uFFFF"),
            ("&#x; &missing; &amp;amp;", "&#x; &missing; &amp;", "&#x; &missing; &amp;")
        })
        {
            var input = $"<a href='{source}'>{source}</a>";
            var html = HtmlFacts.ParseWithRawAttributes(input);
            var value = html.RawAttributes.Elements.Single(e => e.Name == "a").Attributes.Single().Value;
            await Assert.That(html.Facts.BodyText).IsEqualTo(text);
            await Assert.That(value.Decoded).IsEqualTo(attribute);
            await Assert.That(value.Raw).IsEqualTo(source);
            await Assert.That(HtmlLiteralFacts.Parse(input).Urls.Single().Value.Value).IsEqualTo(attribute);
        }
    }

    [Test]
    public async Task EveryNamedReferenceRetainsItsOriginalSpanAndIndependentWhatwgValue()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "HtmlTokenization", "named-character-references.json");
        using var expected = JsonDocument.Parse(await File.ReadAllTextAsync(path));
        var count = 0;
        foreach (var item in expected.RootElement.EnumerateObject())
        {
            var facts = HtmlLiteralFacts.Parse($"<a href='{item.Name}'>X</a>");
            var url = facts.Urls.Single();
            await Assert.That(url.RawValue).IsEqualTo(item.Name);
            await Assert.That(url.Value.Value).IsEqualTo(item.Value.GetString());
            await Assert.That(url.Value.Segments.Single().Source).IsEqualTo(new HtmlSpan(9, item.Name.Length));
            count++;
        }
        await Assert.That(count).IsEqualTo(2231);
    }

    [Test]
    public async Task NonMarkupAndIncompleteInputCannotContributeSpuriousLinks()
    {
        const string html = "<!--<a href=comment>--><title><a href=title></title><textarea><a href=textarea></textarea>"
            + "<script>let text = '<a href=script>'</script><style>p:before{content:'<a href=style>'}</style>"
            + "<template><a href=inert></a></template><a href=active href=duplicate>Real</a>";
        var facts = HtmlLiteralFacts.Parse(html);
        await Assert.That(facts.Urls.Single().RawValue).IsEqualTo("active");
        await Assert.That(facts.TokenizerDiagnostics.Single().Code).IsEqualTo("duplicate-attribute");
        await Assert.That(HtmlFacts.Parse(html).Elements.Count(e => e.Name == "a")).IsEqualTo(1);
        var incomplete = HtmlLiteralFacts.Parse(html + "<a href='unfinished");
        await Assert.That(incomplete.Status).IsEqualTo(HtmlTokenizationStatus.Partial);
        await Assert.That(incomplete.Urls).IsEmpty();
    }

    [Test]
    public async Task ExternalDocumentBudgetsRejectPartialInput()
    {
        foreach (var (source, limits, code) in new[]
        {
            ("abcdef", new HtmlTokenizerLimits { MaxInputChars = 3 }, "input-char-budget"),
            ("😀😀", new HtmlTokenizerLimits { MaxInputUtf8Bytes = 4 }, "input-byte-budget"),
            ("<a><b>", new HtmlTokenizerLimits { MaxTokens = 1 }, "token-budget"),
            ("<p a b>", new HtmlTokenizerLimits { MaxAttributesPerTag = 1 }, "attribute-budget"),
            ("<p x='abcd'>", new HtmlTokenizerLimits { MaxValueChars = 3 }, "value-budget"),
            ("abcdef", new HtmlTokenizerLimits { MaxDecodedChars = 3 }, "decoded-char-budget"),
            ("&amp;&lt;", new HtmlTokenizerLimits { MaxSourceSegments = 1 }, "source-segment-budget"),
            ("\0\0\0", new HtmlTokenizerLimits { MaxDiagnostics = 1 }, "diagnostic-budget")
        })
        {
            var result = ExternalHtmlReader.Parse(source, limits: new() { Tokenizer = limits });
            await Assert.That(result.Status).IsNotEqualTo(HtmlTokenizationStatus.Complete);
            await Assert.That(result.TokenizerDiagnostics.Select(d => d.Code)).Contains(code);
        }
    }
}
