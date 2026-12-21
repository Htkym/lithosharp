using System.Text;
using SharpAstro.Fonts.Rendering;
using SharpAstro.Raster;

namespace LithoSharp;

internal sealed class CardRenderer(ManagedFontRasterizer font)
{
    private const int SiteSize = 34;
    private readonly Dictionary<(Rune, int), RgbaGlyphBitmap> subset = [];

    internal RgbaImage Render(string title, string site)
    {
        var image = new RgbaImage(1200, 630);
        image.Clear(new(0x14, 0x1e, 0x30, 255));
        image.FillRect(78, 73, 1122, 87, new(0x53, 0xd3, 0xbb, 255));
        var (size, rows) = CardLayout.Lines(title);
        for (var i = 0; i < rows.Length; i++)
            Draw(image, rows[i], size, 242 + i * 92);
        Draw(image, site, SiteSize, 552);
        return image;
    }

    private void Draw(RgbaImage image, string text, int size, int baseline)
    {
        var x = 78f;
        foreach (var rune in text.Normalize().EnumerateRunes())
        {
            var glyph = Glyph(Rune.IsWhiteSpace(rune) ? new Rune(' ') : rune, size);
            if (x + glyph.AdvanceX > 1122)
            {
                var ellipsis = Glyph(new Rune('…'), size);
                Blit(ellipsis);
                break;
            }
            Blit(glyph);
            x += glyph.AdvanceX;
        }

        void Blit(RgbaGlyphBitmap glyph)
        {
            if (glyph.Width > 0 && glyph.Height > 0)
                image.BlitRgba((int)MathF.Round(x) + glyph.BearingX, baseline - glyph.BearingY, glyph.Rgba, glyph.Width, glyph.Height);
        }
    }

    private RgbaGlyphBitmap Glyph(Rune rune, int size)
    {
        if (subset.TryGetValue((rune, size), out var known))
            return known;
        var glyph = font.RasterizeGlyph("card", size, rune);
        if (glyph.Rgba is null)
            throw new InvalidDataException($"The selected font does not include U+{rune.Value:X4} ({rune}).");
        if (size == SiteSize)
        {
            for (var i = 0; i < glyph.Rgba.Length; i += 4)
            {
                glyph.Rgba[i] = 0x91;
                glyph.Rgba[i + 1] = 0xe4;
                glyph.Rgba[i + 2] = 0xd6;
            }
        }
        subset.Add((rune, size), glyph);
        return glyph;
    }
}
