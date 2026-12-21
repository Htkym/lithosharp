using System.Reflection;

namespace LithoSharp.LanguageServer.Tests;

public sealed class PublicTypeLanguageFeatureTests
{
    [Test]
    public async Task ExportedLanguageServerTypesHaveNoUnionOrClosedAttributes()
    {
        var attributedTypes = typeof(LspServer).Assembly.GetExportedTypes()
            .Where(type => type.CustomAttributes.Any(attribute => attribute.AttributeType.FullName is
                "System.Runtime.CompilerServices.UnionAttribute" or "System.Runtime.CompilerServices.IsClosedTypeAttribute"))
            .Select(type => type.FullName).ToArray();

        await Assert.That(attributedTypes).IsEmpty();
    }

    [Test]
    public async Task ReferenceResponseUsesTheSharedUnionAttribute()
    {
        var response = typeof(LspServer).GetNestedType("ReferenceResponse", BindingFlags.NonPublic)!;
        var attribute = response.CustomAttributes.Single(attribute =>
            attribute.AttributeType.FullName == "System.Runtime.CompilerServices.UnionAttribute");

#if NET11_0_OR_GREATER
        await Assert.That(attribute.AttributeType.Assembly).IsEqualTo(typeof(object).Assembly);
#else
        await Assert.That(attribute.AttributeType.Assembly).IsEqualTo(typeof(LithoSharp.Configuration.SiteSettings).Assembly);
#endif
    }
}
