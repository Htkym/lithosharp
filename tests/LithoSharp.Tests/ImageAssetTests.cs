using LithoSharp.Quality;
using LithoSharp.Testing;

namespace LithoSharp.Tests;

public sealed class ImageAssetTests
{
    [Test]
    public async Task UnknownDimensionsAreOmittedAndInventedFactsAreRejected()
    {
        var unknown = new ImageSource("/existing.svg");
        var escapedUrl = "/assets/photo%20one.png?x=1&y=2";
        var escaped = new ImageSource(escapedUrl);
        var html = ResponsiveImage.Render(AssetRegistry.Empty, new ImageDescriptor([unknown], unknown), "").ToHtmlString();
        await Assert.That(escaped.GetUrl(AssetRegistry.Empty)).IsEqualTo(escapedUrl);
        await Assert.That(html!.Contains("width=", StringComparison.Ordinal)).IsFalse();
        await Assert.That(html.Contains("srcset=", StringComparison.Ordinal)).IsFalse();
        await Assert.That(() => new ImageMetadata(0, 2, "image/png", ImageMetadataProvenance.Declared)).Throws<ArgumentOutOfRangeException>();
        await Assert.That(() => new ImageSource("javascript:alert(1)")).Throws<ArgumentException>();
        foreach (var invalidUrl in new[]
        {
            "/\\evil.example/image.png", "//evil.example/image.png", "/assets\\image.png",
            "/assets/\timage.png", "/assets/\nimage.png", "/assets/%0dimage.png", "/%5cevil.example/image.png",
            "https://user:password@cdn.example.test/image.png", "https://cdn.example.test\\image.png"
        })
            await Assert.That(() => new ImageSource(invalidUrl)).Throws<ArgumentException>();
        await Assert.That(() => new ImageSource("/image.png", new ImageMetadata(1, 1, "image/png", ImageMetadataProvenance.Decoded))).Throws<ArgumentException>();
        await Assert.That(() => new ImageDescriptor([unknown], new ImageSource("/other.png"))).Throws<ArgumentException>();
    }

    [Test]
    [Arguments("logo.avif", "avif")]
    [Arguments("", "webp")]
    [Arguments("", "png")]
    public async Task InvalidRasterRequestsFailBeforeRendering(string font, string format)
    {
        var site = new DocsSite { Cards = new SocialCards(font, format) };
        var error = await Assert.That(site.Validate).Throws<InvalidDataException>();
        await Assert.That(error!.Message).Contains("Raster cards");
    }

    [Test]
    [Arguments("/existing.png?token=,")]
    [Arguments("/existing.png#view,")]
    public async Task SrcsetRejectsTrailingLiteralCommasButSrcOnlyImagesPreserveThem(string url)
    {
        var source = new ImageSource(url, new ImageMetadata(80, 40, "image/png", ImageMetadataProvenance.Declared));
        await Assert.That(source.GetUrl(AssetRegistry.Empty)).IsEqualTo(url);
        await Assert.That(() => ResponsiveImage.Render(AssetRegistry.Empty, new ImageDescriptor([source], source), ""))
            .Throws<InvalidOperationException>().WithMessageContaining("%2C");
        var fallback = new ImageSource("/fallback.jpg", new ImageMetadata(80, 40, "image/jpeg", ImageMetadataProvenance.Declared));
        await Assert.That(() => ResponsiveImage.Render(AssetRegistry.Empty, new ImageDescriptor([source, fallback], fallback), ""))
            .Throws<InvalidOperationException>().WithMessageContaining("%2C");

        var unknown = new ImageSource(url);
        using var document = SiteTestDocument.Parse(
            ResponsiveImage.Render(AssetRegistry.Empty, new ImageDescriptor([unknown], unknown), "").ToHtmlString());
        var image = document.Snapshot.Query("img")!;
        await Assert.That(image.GetAttribute("src")).IsEqualTo(url);
        await Assert.That(image.GetAttribute("srcset")).IsNull();
    }

    [Test]
    [Arguments("/existing.png?token=first,second%2C")]
    [Arguments("/existing.png#first,second%2c")]
    [Arguments("https://cdn.example.test/existing.png?token=first,second%2c&signature=MiXeD")]
    public async Task SrcsetPreservesInternalAndPercentEncodedCommas(string url)
    {
        var source = new ImageSource(url, new ImageMetadata(80, 40, "image/png", ImageMetadataProvenance.Declared));
        using var document = SiteTestDocument.Parse(
            ResponsiveImage.Render(AssetRegistry.Empty, new ImageDescriptor([source], source), "").ToHtmlString());
        var image = document.Snapshot.Query("img")!;
        await Assert.That(image.GetAttribute("src")).IsEqualTo(url);
        var srcset = image.GetAttribute("srcset")!;
        await Assert.That(srcset).IsEqualTo($"{url} 80w");
        await Assert.That(SrcsetUrlScanner.Read(srcset, default).Single()).IsEqualTo(url);
    }
}
