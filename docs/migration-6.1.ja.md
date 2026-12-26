# LithoSharp 6.1 への移行

[English](migration-6.1.md)

6.0 のプロジェクトでは、既存の `lithosharp.json`、公開 URL、Markdown 原稿をそのまま使えます。旧版のサイトは、先に [5.x から 6.0 への移行手順](migration-6.0.ja.md)を確認してください。

## インストールしたツールを確認する

CLI とサイトで使用する LithoSharp パッケージを 6.1.0 に揃えます。VS Code では拡張機能 0.8.0 を使います。公開状況は[配布ガイド](distribution.ja.md)で確認してください。ネイティブ版は実行ファイルと同梱ディレクトリを一緒に配置します。MDX を使う場合は、新しいインストール先でワーカーの依存関係を復元してください。

```sh
lithosharp capabilities --format json
lithosharp build MyDocs --verify-hashes
```

`tool.version` と `core.version` が両方とも `6.1.0` であることを確認します。状態ディレクトリは公開ファイルと分けてください。初回ビルドでキャッシュが更新されます。コピーや復元でサイズと更新日時が変わらない可能性がある場合は `--verify-hashes` を使います。

`.lithosharp/pages/` と `.lithosharp/stages/` を保存する空き容量を確保してください。大規模サイトの初回生成には 6.0 より時間がかかることがあります。次回からはページ本文や工程ごとの処理結果を再利用できます。[処理時間と保存容量の実測値](performance.ja.md)をご覧ください。

## 公開ファイルを比較する

外部からのリンクとアンカーを以前のサイトと比較します。出力ディレクトリ全体を一緒に配信してください。大規模サイトでは同じビルドで生成した `assets/nav-*.json`、`search-index.json`、`search/` 内のファイルが必要です。コードブロックに独自のスタイルを設定している場合は、両方のテーマで表示を確認します。Markdown ミラーには元のコードが残ります。

`"okf": true` を設定すると、生成されるバンドルは OKF 0.3 に準拠します。概念ファイルのパスは `knowledge/index.md` から取得します。たとえば公開 URL が `guide/` の場合、概念ファイルは `knowledge/guide.md` になります。`lithosharp okf validate --input MyDocs/dist/knowledge --strict-lint` で検証してください。

## クライアントが参照できる範囲を選ぶ

MCP クライアントでローカルのサイトを参照するには、[Agent Ready](agent-ready.ja.md) の出力に対して `lithosharp mcp MyDocs/dist` を使います。Skills over MCP に対応するクライアントでは `lithosharp-query` を読み込めます。コード例のコンパイルは信頼できるプロジェクトで明示的に有効にしてください。[コード例の実行検査](code-example-verification.ja.md)には別途 `test-examples` を使います。
