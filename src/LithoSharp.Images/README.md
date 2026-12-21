# Social cards in LithoSharp

English | [日本語](https://github.com/Htkym/lithosharp/blob/main/src/LithoSharp.Images/README.ja.md)

Image support ships with LithoSharp 6.0.0. A separate `LithoSharp.Images` package is no longer required.

Every page has a deterministic 1200 × 630 SVG in `cards/` and an `og:image` URL. Set `site.baseUrl` to your public URL. For a raster image, supply a local font that covers your page titles and select `png` or `webp`.

```json
{ "cards": { "font": "fonts/Guide.ttf", "format": "webp" } }
```

The optional renderer uses the bundled .NET 11 companion. Verify your font license before using it. Raster output keeps the original SVG alongside the PNG or WebP. See [assets and images](https://github.com/Htkym/lithosharp/blob/main/docs/assets-and-images.md).

## Check a generated social card

Build a page with a Japanese title and follow its `og:image` URL. Verify the deployment prefix, MIME type and title glyphs in the downloaded image. If the host serves a fallback HTML page at that URL, fix the upload path first.
