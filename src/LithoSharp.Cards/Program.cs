using System.Text.Json;
using ImgSmush;
using LithoSharp;
using SharpAstro.Fonts.Rendering;
using SharpAstro.Png;

try
{
    var request = JsonSerializer.Deserialize<Request>(Console.OpenStandardInput(), JsonSerializerOptions.Web)
        ?? throw new InvalidDataException("Expected a card rendering request.");
    if (request.Format is not ("png" or "webp") || request.Cards is null)
        throw new InvalidDataException("Expected png or webp and a cards array.");
    using var font = new ManagedFontRasterizer(cacheRasters: false);
    if (!Path.IsPathFullyQualified(request.Font) || !font.RegisterFontFromMemory("card", File.ReadAllBytes(request.Font)))
        throw new InvalidDataException("Provide the absolute path to a readable font.");
    var renderer = new CardRenderer(font);
    foreach (var card in request.Cards)
    {
        if (card is null || string.IsNullOrWhiteSpace(card.Title) || card.Site is null || !Path.IsPathFullyQualified(card.Path))
            throw new InvalidDataException("Each card must have a title, site and absolute output path.");
        var image = renderer.Render(card.Title, card.Site);
        var bytes = request.Format == "png"
            ? PngWriter.Encode(image.Pixels, image.Width, image.Height)
            : Smush.ToWebp(image.Pixels, image.Width, image.Height, new WebpOptions { Lossless = true });
        Directory.CreateDirectory(Path.GetDirectoryName(card.Path)!);
        using var output = new FileStream(card.Path, FileMode.CreateNew, FileAccess.Write);
        output.Write(bytes);
    }
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine($"LSCARD001: {error.Message}");
    return 1;
}

internal sealed record Request(string Font, string Format, Card[] Cards);
internal sealed record Card(string Title, string Site, string Path);
