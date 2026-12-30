---
title: API リファレンス
supported_version: "6.3"
---

`api.projects` に .NET プロジェクトを指定すると、コンパイラーが公開シンボルとコンパイラー生成の XML を読み取ります。メソッドのオーバーロードは 1 ページにまとまり、シグネチャごとにアンカーが付きます。

```json
{
  "api": { "projects": ["../Library/Library.csproj"] }
}
```

API の生成には SDK と、対象プロジェクトへのアクセスが必要です。評価やビルドでプロジェクト固有の処理が実行されるため、信頼できるプロジェクトを指定してください。

## パッケージの API を調べる

このサイトでは、選択した NuGet のアセンブリと対応する XML を読み取ります。日本語ページでは XML の説明を翻訳し、識別子、パラメーター名、シグネチャは維持しています。XML に説明がない宣言には、その旨を表示します。

| ライブラリ | 英語 | 日本語 |
|---|---|---|
| コアと画像処理 | [LithoSharp](/api/en/lithosharp/) | [LithoSharp](/api/ja/lithosharp/) |
| MDX 描画 | [LithoSharp.Mdx](/api/en/lithosharp.mdx/) | [LithoSharp.Mdx](/api/ja/lithosharp.mdx/) |
| 出力のテスト | [LithoSharp.Testing](/api/en/lithosharp.testing/) | [LithoSharp.Testing](/api/ja/lithosharp.testing/) |
| 実行例 | [英語版](/api/en/) | [日本語版](/api/ja/) |

[型付きコンテンツの実例](/examples/ja/typed-content/)から、テストで呼び出しているメソッドの説明を確認できます。

## 生成されたリファレンスの確認

ガイドからオーバーロードのあるメソッドに移動して個々のシグネチャを選び、ガイドに戻るリンクも確認します。[コード例の検証手順](/reference/ja/code-example-verification/)では、API を呼ぶ C# のコードをコンパイルする方法を説明しています。

## OpenAPI と変更の影響

`lithosharp.json` の `api.openapi` に、`Microsoft.AspNetCore.OpenApi` などで出力した OpenAPI 3.0 / 3.1 の JSON ファイルを指定します。外部参照は事前に同じファイルにまとめてください。ローカルの `$ref` からスキーマのページに移動できます。

操作には `O:GET /items`、スキーマには `S:Item`、3.1 の Webhook には `O:POST webhook:orderCreated` を使います。`lithosharp mcp dist/` の `get_api_symbol` に同じ ID を渡すと、リクエスト本文、応答、プロパティを確認できます。

`lithosharp api-diff --baseline previous.json --format markdown` で、変更箇所と影響を受ける記事を確認できます。.NET ライブラリを比較するときは、以前の DLL または NuGet パッケージを指定します。
