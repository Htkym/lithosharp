# LithoSharpのドキュメント

[English](README.md)

LithoSharp 6.3 では、Markdown と JSON の設定ファイルからドキュメントを公開できます。最初の手順は[クイックスタート](quickstart.ja.md)、既存サイトへの導入判断は[導入ガイド](adoption-guide.ja.md)をご覧ください。

## ファイルや診断から v6 の手順を探す

| 手元にあるもの | 手順 |
|---|---|
| `lithosharp.json` と Markdown | [ビルドとプレビュー](quickstart.ja.md)を試し、[ナビゲーションと検索](docs-template.ja.md)を設定する |
| `.csproj` または `.slnx` | [.NET API のページを生成](code-example-verification.ja.md)する。サイトの構成を C# で決める場合は[ファクトリを実装](cli.ja.md)する |
| MCP クライアント | [サイトの検索、出典の引用、Skills over MCP での `lithosharp-query` の読み込み](agent-ready.ja.md)を試す |
| OpenAPI 3.0 または 3.1 の JSON | [操作、Webhook、スキーマを公開](cli.ja.md#openapi-リファレンスを公開する)し、[`api-diff` で影響を受ける記事を特定](code-example-verification.ja.md)する |
| 翻訳した記事 | [原文と訳文の更新状況や構造を検査](cli.ja.md)し、[Git の差分を校正](proofreading.ja.md)する |
| C# のコード例 | [コンパイルを検査し、信頼できる例を `test-examples` で実行](code-example-verification.ja.md)する |
| 6.2 のサイト | [ツールを更新し、API の参照と MCP の応答を確認する](migration-6.3.ja.md) |
| 6.1 のサイト | [バンドルと API の設定を確認する](migration-6.2.ja.md) |
| 6.0 のサイト | [CLI を更新して公開ファイルを確認](migration-6.1.ja.md)する |
| 外部からリンクされている v5 サイト | [パッケージ、コマンド、URL を移行](migration-6.0.ja.md)する |
| `LMD005` や `LSM013` などの診断 | [エラーが発生した段階を調べ、原稿を修正](diagnostics.ja.md)する |
| 生成済みの `dist/` | [リンクを検査し、公開済みの基準と比較](generated-output-checks.ja.md)する |
| `llms-index.json` | [記事やシンボルから Markdown の URL を探す](agent-ready-metadata.ja.md) |
| 設計ノートと C# のコード | [SharpDeps で検査し、ノートと .NET API を一緒に公開する](knowledge-network.ja.md) |
| ローカルの OKF バンドル | [内容を調べて検証](open-knowledge-format.ja.md)する |

## 最初のサイトを作る

- 新しいディレクトリで[サイトの作成、ビルド、プレビュー](quickstart.ja.md)を試します。
- 意図的にリンクを壊し、[編集から修正までの流れ](golden-path.ja.md)を確認します。
- 公開先の URL を維持しながら[6.0 から更新](migration-6.1.ja.md)するか、[5.x から移行](migration-6.0.ja.md)します。
- [C# の実例](../samples/LithoSharp.DocsSample/README.ja.md#cの型定義から生成物の検査まで)を参照できます。

## コンテンツと表示を選ぶ

- [Docs の設定](docs-template.ja.md)と [CSS](layout-css-contract.ja.md) でナビゲーションや表示を調整します。
- [型付き Markdown](typed-markdown-collections.ja.md)、[型付き YAML](typed-yaml-collections.ja.md)、[ソースジェネレーター](source-generators.ja.md)で C# からコンテンツを扱う方法を説明します。
- [MDX](mdx.ja.md) では React コンポーネントを追加できます。[アセットと画像](assets-and-images.ja.md)では、公開ファイルや共有用のカード画像を扱います。
- [API リファレンスとコード例](code-example-verification.ja.md)では、API とガイドを関連付けます。
- [Markdown 出力](agent-ready.ja.md)、[機械可読なメタデータ](agent-ready-metadata.ja.md)、[Open Knowledge Format](open-knowledge-format.ja.md) では、公開記事をツールから利用する方法を説明します。
- 既存サイトの変換には [Docusaurus からの移行](docusaurus-migration.ja.md)を参照してください。

## Markdownと編集を設定する

- [Markdown 構文](markdown-profiles.ja.md)、[Syntamark との連携](syntamark-contracts.ja.md)、[メタデータの制約](semantic-constraints.ja.md)
- [VS Code](../extensions/lithosharp-vscode/README.ja.md)、[言語サーバー](language-server.ja.md)、[参照先の編集](reference-editing.ja.md)、[C# の名前変更プレビュー](csharp-reference-rename.ja.md)
- 原稿上の範囲、クイックフィックス、SARIF を利用した[日本語校正](proofreading.ja.md)

## 診断・テスト・運用

- [CLI コマンド](cli.ja.md)、[診断一覧](diagnostics.ja.md)、[ツールの対応機能](tooling-capabilities.ja.md)
- [生成時の検査](site-quality.ja.md)、[既存の出力の検査](generated-output-checks.ja.md)、[互換性](compatibility-contract.ja.md)
- [テスト](testing.ja.md)、[スナップショットの検索](Testing-v2-api.ja.md)、[ファイル監視の検証](formal-verification.ja.md)
- [ビルドの処理順](build-graph.ja.md)、[増分処理](incremental-builds.ja.md)、[性能](performance.ja.md)、[既知の制約](known-limitations.ja.md)

## パッケージを選ぶ

[配布とインストール](distribution.ja.md)で CLI、3 つのランタイムパッケージ、エディター拡張機能を紹介します。CLI とパッケージのバージョンは合わせてください。

## 言語と過去の資料

各ガイドの先頭に言語切り替えのリンクがあります。旧版からの移行については、[5.0](migration-5.0.ja.md)、[3.0](migration-3.0.ja.md)、[2.2](migration-2.0.ja.md) の移行ガイドを参照してください。
