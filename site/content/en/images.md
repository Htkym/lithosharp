---
title: Assets and PNG images
supported_version: "6.1"
---

Put files to publish under `public/`. For example, `public/images/logo.png` is available at `/images/logo.png` under the deployment path. Reference it with `![Product logo](/images/logo.png)`. Use descriptive text for readers who cannot see the image.

## Social cards

The default card is an SVG with the page title and site name. For a raster card, choose PNG or WebP and provide a local font that covers all languages in your titles.

```json
{
  "cards": { "font": "fonts/site.ttf", "format": "png" }
}
```

Place the font inside your project and check its redistribution terms before putting it in a public directory. Test the generated card with a long title and Japanese text.

## Assets generated in C#

`DocsSite.Assets` maps output paths to byte arrays. The image APIs are part of the [Core package](/api/en/lithosharp/) in v6. Avoid emitting a generated asset at a path already used by a public input.

## Check a shared link

Open the generated page source and find `og:image`. Load that URL directly under the production base path. If Japanese characters are missing in a raster card, check the selected font's glyph coverage in the [image guide](/reference/en/assets-and-images/).
