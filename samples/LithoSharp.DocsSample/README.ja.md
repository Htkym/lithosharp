# LithoSharp.DocsSample

[English](https://github.com/Htkym/lithosharp/blob/main/samples/LithoSharp.DocsSample/README.md) | 日本語

`content/` の Markdown と、`typed-content/` の原稿から生成したカタログを 1 つのサイトにまとめます。リポジトリ指定の SDK と .NET 10 ランタイムを用意し、リポジトリのルートから次のコマンドを実行してください。

```sh
cd samples/LithoSharp.DocsSample
dotnet run -c Release -f net10.0
```

生成結果は `dist/` にあります。サンプルのディレクトリで LithoSharp 6.0.0 を使うと、同じファクトリでビルドとプレビューができます。

```sh
lithosharp build LithoSharp.DocsSample.csproj
lithosharp serve LithoSharp.DocsSample.csproj
```

[SiteFactory.cs](SiteFactory.cs) では公開日時、対象環境、下書きかどうかで記事を選びます。毎回同じ記事を表示するため、判定日時は UTC の 2026 年 9 月 8 日です。[MarkdownComponents.cs](MarkdownComponents.cs) ではバージョンバッジの属性を読み取り、`HtmlNode` を返します。

このサンプルはリポジトリ内のプロジェクトを直接参照します。別のプロジェクトで利用する場合は[型付きコレクションの手順](https://github.com/Htkym/lithosharp/blob/main/docs/typed-markdown-collections.ja.md)をご覧ください。
