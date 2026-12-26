# LithoSharp.Sample

[English](https://github.com/Htkym/lithosharp/blob/main/samples/LithoSharp.Sample/README.md) | 日本語

[BlogSampleFactory](SiteFactory.cs) は `BlogSiteTemplate` を使い、ヘッダーに検索欄を備えたブログを生成します。リポジトリ指定の SDK と .NET 10 ランタイムを用意し、リポジトリのルートから実行してください。

```sh
cd samples/LithoSharp.Sample
dotnet run -c Release -f net10.0
```

`content/` の原稿を編集すると、ビルド時に HTML、ソーシャルカード、Markdown 版の各ページを `dist/` に生成します。LithoSharp 6.1.0 で変更をプレビューする場合は、サンプルのディレクトリで次のコマンドを実行します。

```sh
lithosharp build LithoSharp.Sample.csproj
lithosharp serve LithoSharp.Sample.csproj
```

C# プロジェクトを使わずにブログを作る場合は `lithosharp init` を実行し、`lithosharp.json` に `"blog": true` を指定します。旧 URL の接頭辞を残すには `"routePrefix": "posts"` を指定します。[移行手順](https://github.com/Htkym/lithosharp/blob/main/docs/migration-6.0.ja.md)もご覧ください。

## ブログの一覧を確認する

`content/welcome.md` のタイトルを変えて再ビルドし、ホームページと `llms-index.json` に新しいタイトルが載っていることを確認します。一覧のリンクから以前と同じアドレスで記事を開けるかも確かめます。
