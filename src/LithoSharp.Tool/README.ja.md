# LithoSharp.Tool のコマンド

[English](https://github.com/Htkym/lithosharp/blob/main/src/LithoSharp.Tool/README.md) | 日本語

Markdown、.NET API、OpenAPI 3.0 または 3.1 の JSON から検索できるドキュメントを生成する CLI です。**MCP サーバーと Skills over MCP 用の `lithosharp-query` スキルを同梱しています。** AI アシスタントは手元のサイトを検索し、引用する節の本文や API のシグネチャを確認できます。

ネイティブ版は `init`、Markdown のビルド、`serve`、`lsp`、生成済みサイトの検索を単一の実行ファイルで処理します。C# ファクトリ、API 抽出、MDX、画像のラスター化やほかのコマンドで使うため、同梱の補助ディレクトリも一緒に保管してください。

## ガイドを作る

同梱のコンパイラーとカード画像の生成プログラムは、.NET ツール版の CLI と同じランタイムで動作します。.NET 10 または 11 の SDK で、次のコマンドを新しい作業ディレクトリから実行します。Windows での実行ファイルは `.tools/lithosharp.exe` です。

```sh
dotnet tool install LithoSharp.Tool --version 6.3.0 --tool-path .tools
.tools/lithosharp init Guide
.tools/lithosharp build Guide --dry-run
.tools/lithosharp build Guide --emit-deploy-manifest deploy.json
.tools/lithosharp serve Guide
```

プレビュー中に `Guide/content/welcome.md` を編集して保存すると、プレビューが更新されます。検証に失敗した場合は前のページを表示したまま、エラーを知らせます。

配信前に `Guide/lithosharp.json` の `site.baseUrl` を公開先に合わせます。配信するのは `Guide/dist/` の中身です。`Guide/.lithosharp/` は非公開にしてください。管理ファイルの保存先は `--state-dir` で変更できます。配信マニフェストにはサイズ、MIME タイプ、SHA-256 が記録されます。

## 既存サイトを扱う

- 信頼できる `ISiteFactory` を使う場合は `lithosharp build MySite.csproj` を実行します。プロジェクトの評価とコードの実行を伴います。
- 配信ディレクトリは `lithosharp verify-dist -o Guide/dist --base-url https://example.com/` で検査できます。URL は実際の配信先に合わせてください。
- 事前検査、校正、Open Knowledge Format、移行の各コマンドは `lithosharp --help` で確認できます。

[コマンド一覧](https://github.com/Htkym/lithosharp/blob/main/docs/cli.ja.md)、[JSON Schema](https://github.com/Htkym/lithosharp/blob/main/schemas/lithosharp.schema.json)、[6.0 からの更新手順](https://github.com/Htkym/lithosharp/blob/main/docs/migration-6.1.ja.md)、[5.x からの移行手順](https://github.com/Htkym/lithosharp/blob/main/docs/migration-6.0.ja.md)、[配布状況](https://github.com/Htkym/lithosharp/blob/main/docs/distribution.ja.md)もご覧ください。

## 事前検査

```sh
.tools/lithosharp preflight --mode static --input Guide/content/welcome.md --format json
```

静的な事前検査はプロジェクトを評価せずに指定したファイルを調べます。`.tools/lithosharp preflight Guide.csproj --mode trusted` はプロジェクトをコンパイルしてファクトリを実行するため、信頼できる入力だけに使ってください。どちらも検査範囲は一部です。描画結果を含めて検査するには `build --dry-run` を使います。

## ローカルサイトを検索する

MCP クライアントで標準入出力を選び、実行ファイルに `.tools/lithosharp` の絶対パスを、引数に `mcp` と `Guide/dist` の絶対パスをそれぞれ指定します。上の作業ディレクトリから起動する場合のコマンドは `.tools/lithosharp mcp Guide/dist` です。プレビューは停止して構いません。

「First steps 節ではどのコマンドを勧めていますか。出典を添えてください」と尋ねてみましょう。Skills over MCP に対応したクライアントは、サーバーから `lithosharp-query` を読み込めます。`search_docs`、`get_section`、`get_api_symbol` を直接呼ぶこともできます。[MCP ガイド](https://github.com/Htkym/lithosharp/blob/main/docs/agent-ready.ja.md)に使用例と、コンパイル検査を有効にする条件をまとめています。
