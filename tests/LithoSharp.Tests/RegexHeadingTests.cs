namespace LithoSharp.Tests;

public sealed class RegexHeadingTests
{
    [Test]
    public async Task PreservesMultilineHeadingTextAndRequiresMatchingLevels()
    {
        const string html = """
            <h1 id="intro">First
            <em
            class="token">&amp; second</em></h1>
            <h3 id="wrong">Ignored</h2>
            """;

        var normalized = SiteGenerator.NormalizePostBodyHeadings(html);
        await Assert.That(normalized).IsEqualTo("""
            <h2 id="intro">First
            <em
            class="token">&amp; second</em></h2>
            <h3 id="wrong">Ignored</h2>
            """);
        var heading = SiteGenerator.ExtractTemplateHeadings(normalized).Single();
        await Assert.That(heading.Level).IsEqualTo(2);
        await Assert.That(heading.Id).IsEqualTo("intro");
        await Assert.That(heading.Text).IsEqualTo("First\n& second");
    }
}
