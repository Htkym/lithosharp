# LithoSharp 6.2 から 6.3 に更新する

[English](migration-6.3.md)

`lithosharp.json` の変更は不要です。`LithoSharp` の参照を 6.3.0 に更新し、`LithoSharp.Mdx` や `LithoSharp.Testing` を使う場合はバージョンをそろえてください。ランタイムとコンパイラー拡張は [Syntamark 4.1.0](syntamark-contracts.ja.md) を使います。

## CLI を更新してビルドし直す

`.tools` に [CLI をインストール](distribution.ja.md)してある場合は、`MyDocs` の親ディレクトリで次のコマンドを実行します。

```sh
dotnet tool update LithoSharp.Tool --version 6.3.0 --tool-path .tools
.tools/lithosharp capabilities --format json
.tools/lithosharp build MyDocs --verify-hashes
```

`tool.version` と `core.version` がどちらも `6.3.0` になっていることを確認してください。

.NET ツールにはランタイムごとにコンパイラーとカード画像の生成プログラムが同梱されています。.NET 10 版を使う場合、どちらを動かすにも .NET 11 は不要です。API を抽出するプロジェクトに必要な SDK は別途用意してください。

初回のビルドでは[キャッシュしたページの解析結果](incremental-builds.ja.md)を作り直すことがあります。管理対象ファイルのマニフェストは非公開の状態ディレクトリに残してください。

## 公開する API を確認する

[OpenAPI 3.1](cli.ja.md#openapi-リファレンスを公開する) を使う場合は、新たに生成される Webhook のページとスキーマへのリンクを確認します。`.tools/lithosharp api-diff MyDocs --baseline previous.json --format json` で、以前の JSON と `api.openapi` で指定した入力を比較します。[`impacts`](code-example-verification.ja.md) に示された原稿の位置を確認してください。

`MyDocs/dist` を [MCP](agent-ready.ja.md) で参照している場合は、ビルド後にサーバーを再起動してください。`get_api_symbol` の応答に加わる `requestBody`、`responses`、`properties` は、該当する節があるときだけ返される Markdown 形式の文字列です。候補が複数あれば、エラーに表示された完全なドキュメント ID で再度問い合わせます。
