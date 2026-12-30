---
title: 機能ガイド
supported_version: "6.3"
---

まず [Markdown のサイト](quickstart.md)を作成し、必要に応じて機能を追加してください。

## C# で要件を定義し、Markdown で文書を書く

`StaticContentCollection` で記事のメタデータを定義します。生成されたバインダーが必須項目を検査し、YAML の値を C# モデルの型に変換します。このサイトの[実例](/examples/ja/typed-content/)は、1 つのコレクションから英語版と日本語版を公開しています。

## 読者が探しやすいドキュメントにする

関連する原稿をディレクトリにまとめます。`[最初のページ](quickstart.md#最初のページを編集する)` のように、原稿のファイル名と見出しを指定すると、[Markdown 上でも移動できるリンク](quickstart.md#最初のページを編集する)になります。

## ナレッジのバンドルを検証して公開する

[ローカルのバンドルを検査](knowledge.md)して、宣言したバージョンと出典を確認します。[実例](/knowledge/index.html)では英語と日本語の原稿を比較できます。

## Markdown にコンポーネントを追加する

[バージョン表示](profiles.md)では、登録したコンポーネントが属性を C# のプロパティに割り当て、HTML ノードを返します。操作できる React コンテンツには [MDX](extended.md) を使えます。

## ガイドとともに API リファレンスを公開する

`api.projects` に .NET プロジェクトを、`api.openapi` に OpenAPI 3.0 / 3.1 の JSON を指定できます。`api-diff` を使うと、シグネチャの変更がどの記事に影響するか分かります。[パッケージの一覧](api.md)から宣言とパラメーター名を調べられます。

## ソースだけでなく出力も検証する

`build` は既存の出力を置き換える前に内部リンクを検査します。`--emit-deploy-manifest` を指定すると、配信するファイルのパスとチェックサムを記録できます。[運用手順](operations.md)もご覧ください。

## サイトを拡張する

C# のファクトリは、サイトの設定を 1 つの `DocsSite` として返します。[型付きページ](typed-content.md)、[ナビゲーション](documentation.md)、[アセット](images.md)を指定できます。

## AI アシスタントが読むファイル

MCP クライアントから `lithosharp mcp MyDocs/dist` を起動すると、手元のサイトを検索できます。[`lithosharp-query` スキル](/reference/ja/agent-ready/)は、検索結果から引用元の節と URL を確認する手順や、API のオーバーロードを特定する方法をアシスタントに伝えます。

既定のビルドでは Markdown 版の記事と[機械可読の索引](/reference/ja/agent-ready-metadata/)が生成されます。見出しや .NET のシンボルを指定してからページを取得できます。出典情報を含むバンドルを別に渡す場合は [Open Knowledge Format](knowledge.md) を使います。
