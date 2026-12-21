# Social cards in LithoSharp

[English](https://github.com/Htkym/lithosharp/blob/main/src/LithoSharp.Images/README.md) | 日本語

LithoSharp 6.0.0 に画像機能を統合しました。`LithoSharp.Images` パッケージを個別に追加する必要はありません。

各ページに対して、1200 × 630 の SVG を `cards/` に生成し、公開先の URL を `og:image` に設定します。`site.baseUrl` を実際の公開先に合わせてください。ラスター画像も使う場合は、タイトルに含まれる文字を表示できるフォントを用意し、`png` または `webp` を選びます。

```json
{ "cards": { "font": "fonts/Guide.ttf", "format": "webp" } }
```

ラスター化には同梱の .NET 11 用プログラムを使います。フォントの利用条件を確認してください。PNG や WebP の生成後も SVG は残ります。詳しくは[画像とアセット](https://github.com/Htkym/lithosharp/blob/main/docs/assets-and-images.ja.md)をご覧ください。
