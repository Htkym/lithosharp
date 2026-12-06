using System.Runtime.CompilerServices;
using LithoSharp.Images;
using LithoSharp.Mdx;
using LithoSharp.Testing;

namespace LithoSharp.Tests;

public sealed class PublicTypeLanguageFeatureTests
{
    [Test]
    public async Task ExportedLibraryTypesHaveNoUnionOrClosedAttributes()
    {
        Type[] libraryTypes = [typeof(SiteGenerator), typeof(DocumentationSite), typeof(PngCodec), typeof(SiteTestHost)];
        var attributedTypes = libraryTypes.SelectMany(type => type.Assembly.GetExportedTypes())
            .Where(type => type.CustomAttributes.Any(attribute => attribute.AttributeType.FullName is
                "System.Runtime.CompilerServices.UnionAttribute" or "System.Runtime.CompilerServices.IsClosedTypeAttribute"))
            .Select(type => type.FullName).ToArray();

        await Assert.That(attributedTypes).IsEmpty();
    }

    [Test]
    public async Task CompilerTypesUseTheTargetFrameworkDefinitions()
    {
        var core = typeof(SiteGenerator).Assembly;
        Type[] compilerTypes = [typeof(IUnion), typeof(UnionAttribute), typeof(IsClosedTypeAttribute)];
        foreach (var type in compilerTypes)
        {
#if NET11_0_OR_GREATER
            await Assert.That(type.Assembly).IsEqualTo(typeof(object).Assembly);
            await Assert.That(core.GetType(type.FullName!)).IsNull();
#else
            await Assert.That(type.Assembly).IsEqualTo(core);
            await Assert.That(type.IsNotPublic).IsTrue();
#endif
        }
    }
}
