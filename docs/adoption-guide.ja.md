# LithoSharpの導入を判断する

[English](adoption-guide.md)

Markdown の編集、サイト内検索、参照先の検査が必要で、静的ファイルを配信できる場合に適しています。一括で移行する前に、実際の原稿を数件選んで試してください。

## 適合条件と運用の負担

Markdown 専用のサイトには CLI と JSON 設定ファイルが必要です。C# ファクトリを使うと、プロジェクトをビルドして原稿を生成したり、メニューを調整したりできます。React コンポーネントを組み込む場合は Node.js ワーカーと依存関係の復元が必要です。それぞれの作業量を見積もります。

## 用途と既存資産から選ぶ

| 既存の資料 | 最初に確認するガイド |
|---|---|
| 相対リンクを含む Markdown | [クイックスタート](quickstart.ja.md) |
| 型を指定した記事のメタデータ | [コンテンツのコレクション](typed-markdown-collections.ja.md) |
| .NET ライブラリ | [API とコード例](code-example-verification.ja.md) |
| Docusaurus の原稿 | [変換レポート](docusaurus-migration.ja.md) |
| React と MDX | [ワーカーの要件](mdx.ja.md) |

## Open Knowledge Format のバンドルを試す

手元のバンドルに対して `lithosharp okf inspect --input knowledge --format json` を実行し、宣言されたバージョン、概念、診断を確認します。公開するファイルを決める前に [OKF のガイド](open-knowledge-format.ja.md)をご覧ください。

## Docsサンプルを試す

[Docs サンプル](../samples/LithoSharp.DocsSample/README.ja.md)を開き、記事を編集してサイトを生成します。評価するときは、リンク切れと必須項目の不足を 1 件ずつ試し、診断とディスクに残るファイルを確認します。

## プロジェクト構成を決める

まず[2 ページのチュートリアル](quickstart.ja.md)を実際の公開先と同じパスで試します。API ページを追加するだけなら JSON の `api.projects` を指定します。ページやメニューをコードで組み立てるときは [C# ファクトリ](cli.ja.md)を選びます。
