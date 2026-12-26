---
title: CLI、エディター、言語サーバー
supported_version: "6.1"
---

`lithosharp init MyDocs` でプロジェクトを作成します。プロジェクトのディレクトリで `lithosharp build` を実行するとサイトが出力されます。検査だけを行うときは `lithosharp build --dry-run`、プレビューを開くときは `lithosharp serve` を使います。

[VS Code 拡張機能](/packages/ja/extensions-lithosharp-vscode/)は `lithosharp lsp` を起動します。CLI にパスを通すか、`lithosharp.cliPath` に実行ファイルを指定してください。プロジェクトのディレクトリを開くと、リンクとフロントマターを検査できます。見出しへの移動や名前の変更では、ファイルをまたぐ参照も確認できます。

`lithosharp capabilities --format json` の `tool.version` を確認します。拡張機能 0.8.0 では LithoSharp.Tool 6.1.0 を使います。`.tools` にインストールした場合は、エディターに同じ実行ファイルを指定し、言語サーバーを再起動してください。

日本語を校正する場合は Python の実行ファイルと Yomiyasu のスクリプトを明示的に設定します。クイックフィックスを適用する前に、修正候補を確認してください。CLI の `proofread` では `--format sarif` を指定できます。[校正ガイド](/reference/ja/proofreading/)に手順があります。

## MCP で記事を検索する

生成後のサイトを検索するには、MCP クライアントに `lithosharp mcp MyDocs/dist` を登録します。Skills over MCP に対応していれば、`lithosharp-query` を読み込めます。ツールを直接使う場合は、`search_docs` の結果からアンカー付きの URL を `get_section` に渡します。[API の検索とコード例の検査](/reference/ja/agent-ready/)もご覧ください。
