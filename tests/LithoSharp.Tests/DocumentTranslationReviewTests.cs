using System.Security.Cryptography;
using System.Text;
using LithoSharp.Configuration;
using LithoSharp.Documentation;
using LithoSharp.Mdx;

namespace LithoSharp.Tests;

public sealed class DocumentTranslationReviewTests
{
    [Test]
    public async Task ReviewUsesExactDocumentIdentitiesAndCannotInferMissingInputsFromPartialSnapshots()
    {
        var source = Revision(new("guide", "v1", "en", "intro"), "en/intro.md", "Original");
        var translation = Revision(source.Key with { Locale = "ja" }, "ja/intro.md", "Translation");
        var review = new DocumentTranslationReview(source, translation);
        var sources = new Dictionary<DocumentKey, DocumentKey> { [translation.Key] = source.Key };
        var partial = DocumentTranslationReviewResult.Inspect([translation], sources, [review], false).Single();
        await Assert.That(partial.State).IsEqualTo(DocumentTranslationReviewState.Unavailable);
        var missing = DocumentTranslationReviewResult.Inspect([translation], sources, [review], true).Single();
        await Assert.That(missing.State).IsEqualTo(DocumentTranslationReviewState.SourceMissing);
        var otherVersion = Revision(source.Key with { Version = "v2" }, source.SourcePath, "Original");
        var reassigned = DocumentTranslationReviewResult.Inspect([source, translation, otherVersion],
            new Dictionary<DocumentKey, DocumentKey> { [translation.Key] = otherVersion.Key }, [review], true).Single();
        await Assert.That(reassigned.State).IsEqualTo(DocumentTranslationReviewState.SourceReassigned);
        var edited = Revision(translation.Key, translation.SourcePath, "Edited translation");
        var changed = DocumentTranslationReviewResult.Inspect([source, edited], sources, [review], true).Single();
        await Assert.That(changed.State).IsEqualTo(DocumentTranslationReviewState.TranslationChanged);
    }

    [Test]
    public async Task MissingAndUnchangedTranslationsWarnUnlessStrict()
    {
        var missing = Inspect("# Original", null);
        await Assert.That(missing.Single().Id).IsEqualTo("LSTR001");
        await Assert.That(missing.Single().Severity).IsEqualTo(Diagnostics.SiteDiagnosticSeverity.Warning);
        var stale = Inspect("# Updated", "# 訳文", strict: true);
        await Assert.That(stale.Single().Id).IsEqualTo("LSTR001");
        await Assert.That(stale.Single().Severity).IsEqualTo(Diagnostics.SiteDiagnosticSeverity.Error);
        await Assert.That(Inspect("# Updated", "# 更新した訳文")).IsEmpty();
    }

    [Test]
    public async Task HeadingLevelsAndExplicitIdsMatterButTranslatedTitlesAndAutomaticSlugsDoNot()
    {
        const string source = "# Original {#intro}\n\n## Part";
        await Assert.That(Inspect(source, "# 翻訳 {#intro}\n\n## 節")).IsEmpty();
        await Assert.That(Inspect(source, "# 翻訳 {#other}\n\n## 節").Single().Id).IsEqualTo("LSTR002");
        var levels = Inspect(source, "# 翻訳 {#intro}\n\n### 節", strict: true);
        await Assert.That(levels.Single().Id).IsEqualTo("LSTR002");
        await Assert.That(levels.Single().Severity).IsEqualTo(Diagnostics.SiteDiagnosticSeverity.Error);
    }

    [Test]
    public async Task FenceComparisonIgnoresCodeAndQuotingAndChecksEachVerificationAttribute()
    {
        const string source = "~~~csharp verify file=\"a b.cs\" region='one'\n# Not a heading\n~~~";
        await Assert.That(Inspect(source, "~~~csharp verify region=one file='a b.cs'\n本文\n~~~")).IsEmpty();
        foreach (var translated in new[]
        {
            "本文", source.Replace("csharp", "js"), source.Replace(" verify", ""),
            source.Replace("a b.cs", "other.cs"), source.Replace("one", "two")
        })
        {
            var issue = Inspect(source, translated).Single();
            await Assert.That(issue.Id).IsEqualTo("LSTR003");
            await Assert.That(issue.Severity).IsEqualTo(Diagnostics.SiteDiagnosticSeverity.Error);
        }
    }

    [Test]
    public async Task ComparesFrontMatterSymbolSetsAcrossDottedAndNestedKeys()
    {
        const string source = "---\nsharpdeps.symbols:\n  - T:A\n  - T:B\n---\n# Original";
        const string target = "---\nsharpdeps:\n  symbols:\n    - T:B\n    - T:A\n---\n# 訳文";
        await Assert.That(Inspect(source, target)).IsEmpty();
        var issue = Inspect(source, target.Replace("T:A", "T:C")).Single();
        await Assert.That(issue.Id).IsEqualTo("LSTR004");
        await Assert.That(issue.Severity).IsEqualTo(Diagnostics.SiteDiagnosticSeverity.Error);
    }

    private static Diagnostics.SiteDiagnostic[] Inspect(string original, string? translated, bool strict = false)
    {
        var source = Revision(new("docs", "v1", "en", "guide"), "guide.md", original);
        var target = Revision(source.Key with { Locale = "ja" }, "guide.ja.md", translated ?? "");
        var review = new DocumentTranslationReview(Revision(source.Key, source.SourcePath, "# Original"),
            Revision(target.Key, target.SourcePath, "# 訳文"));
        var pair = DocumentTranslationReviewResult.Inspect(translated is null ? [source] : [source, target],
            new Dictionary<DocumentKey, DocumentKey> { [target.Key] = source.Key }, [review], true).Single();
        return pair.Verify(ContentLoader.Load(source.SourcePath, original, default)!,
            translated is null ? null : ContentLoader.Load(target.SourcePath, translated, default), target.SourcePath, strict).ToArray();
    }

    private static DocumentRevision Revision(DocumentKey key, string path, string text) =>
        new(key, path, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text))));
}
