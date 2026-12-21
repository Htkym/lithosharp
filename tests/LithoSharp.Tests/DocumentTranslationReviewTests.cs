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

    private static DocumentRevision Revision(DocumentKey key, string path, string text) =>
        new(key, path, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text))));
}
