# LithoSharp 6 で作る Markdown と .NET API ドキュメント

[![build](https://github.com/Htkym/lithosharp/actions/workflows/build.yml/badge.svg)](https://github.com/Htkym/lithosharp/actions/workflows/build.yml)
[![NuGet](https://img.shields.io/nuget/v/LithoSharp.svg)](https://www.nuget.org/packages/LithoSharp)

[English](README.md) | 日本語

LithoSharp は Markdown、.NET API、OpenAPI 3.0 / 3.1 の JSON を、検索できる静的サイトにまとめます。`Microsoft.AspNetCore.OpenApi` で出力した仕様もそのまま使えます。

- **修正が必要な原稿を特定できます。** `api-diff` で以前の契約と比較すると、影響を受けるガイドや C# コード例のファイル名と行番号が分かります。
- **手元のサイトをオフラインで検索できます。** `lithosharp mcp dist/` は `llms-index.json` を読み、`lithosharp-query` を Skills over MCP で提供します。AI アシスタントが出典の節や API の定義を確認できます。
- **掲載するコード例を検査できます。** `csharp verify` を付けたフェンスを Roslyn が対象の .NET プロジェクトに対してコンパイルし、診断を原稿の位置に戻します。
- **Markdown の公開にはネイティブ CLI だけで足ります。** Node.js もアプリケーションサーバーも不要です。生成したファイルを静的ホストへ配置できます。

**LithoSharp 6.3.0** と **Syntamark 4.1.0** が対象です。[インストール](docs/distribution.ja.md) · [6.2 からの更新](docs/migration-6.3.ja.md) · [ドキュメント一覧](docs/README.ja.md) · [AI 向けガイド](llms.txt)

| 目的 | 参照先 |
| --- | --- |
| Markdown を GitHub Pages などの静的ホストで公開する | [クイックスタート](docs/quickstart.ja.md)・[公開 URL と配信先の検査](docs/generated-output-checks.ja.md) |
| .NET API リファレンスを生成し、C# のコード例をコンパイルする | [`api.projects` と `csharp verify`](docs/code-example-verification.ja.md) |
| VS Code でリンク切れを調べ、編集結果を確認する | [言語サーバー](docs/language-server.ja.md)・[診断コード](docs/diagnostics.ja.md) |
| AI アシスタントで手元のガイドを検索する | [MCP、Skills over MCP と Markdown 版](docs/agent-ready.ja.md)・[JSON 索引の各項目](docs/agent-ready-metadata.ja.md) |
| 設計ノートと .NET API の間を行き来する | [OKF、SharpDeps、LithoSharp の使い方](docs/knowledge-network.ja.md) |

## ガイドを公開する

Markdown のサイトにはネイティブ版の `lithosharp` を使えます。ここでは .NET 10 または 11 の SDK で、作業ディレクトリに .NET ツールをインストールします。

```sh
dotnet tool install LithoSharp.Tool --version 6.3.0 --tool-path .tools
.tools/lithosharp init Guide
.tools/lithosharp build Guide
.tools/lithosharp serve Guide --port 4317
```

[プレビュー](http://localhost:4317/welcome.html)を開きます。Windows での実行ファイルは `.tools/lithosharp.exe` です。`Guide/content/welcome.md` を編集して保存すると、プレビューが更新されます。先頭の H1 はページタイトルになり、見出しへのリンクもそのまま使えます。

別の原稿を参照するには、`[設定](./setup.md#install)` のように書きます。ビルド時に公開先の URL に変換し、対応する見出しがなければ、リンクを書いた行と列を示します。

日本語のガイドを `/help/` に置く場合は、`init` で作成した `Guide/lithosharp.json` を次のように変更します。

```json
{
  "$schema": "https://raw.githubusercontent.com/Htkym/lithosharp/main/schemas/lithosharp.schema.json",
  "site": { "title": "操作ガイド", "baseUrl": "https://example.org/help/", "language": "ja", "timeZone": "Asia/Tokyo" },
  "template": { "compactHome": true, "showTopicCards": true, "collapseTopics": true, "enableHeaderSearch": true },
  "footer": "Guide team"
}
```

公開するのは `Guide/dist/` の中身です。管理ファイルは `Guide/.lithosharp/` に保存されます。検証に失敗しても、前回の出力は残ります。

Ctrl+C でプレビューを終了し、設定の変更後にもう一度ビルドします。

| 作業 | コマンド |
| --- | --- |
| 公開前に検証だけを行う | `.tools/lithosharp build Guide --dry-run` |
| パス、サイズ、MIME タイプ、SHA-256 を記録する | `.tools/lithosharp build Guide --emit-deploy-manifest deploy.json` |
| 生成済みの配信ディレクトリを検査する | `.tools/lithosharp verify-dist -o Guide/dist --base-url https://example.org/help/` |

## MCP と Skills over MCP でガイドを検索する

MCP クライアントから `.tools/lithosharp mcp Guide/dist` を起動します。CLI は生成済みのサイトを読み、標準入出力でクライアントと通信します。プレビューは停止して構いません。ネイティブ版なら .NET SDK がない環境でもオフラインで検索できます。

VS Code では`.tools/` と `Guide/` があるフォルダーを開き、[`.vscode/mcp.json`](https://code.visualstudio.com/docs/agents/reference/mcp-configuration) に次のサーバーを登録します。Windows では `command` のパスの末尾に `.exe` を付けてください。

```json
{
  "servers": {
    "lithosharp": {
      "type": "stdio",
      "command": "${workspaceFolder}/.tools/lithosharp",
      "args": ["mcp", "${workspaceFolder}/Guide/dist"]
    }
  }
}
```

「Welcome ページを編集したら何を実行しますか。First steps 節へのリンクを添えてください」と尋ねてみましょう。初期状態のガイドには `lithosharp build` を実行するよう書かれており、出典 URL の末尾は `welcome.html#first-steps` です。

Skills over MCP に対応したクライアントはサーバーから `lithosharp-query` を読み込めます。このスキルは引用前に該当する節を開く手順や、完全な API ID でオーバーロードを特定する方法をアシスタントに伝えます。スキルに未対応でも `search_docs`、`get_section`、`get_api_symbol` を直接呼び出せます。[ツールの使用例とプロジェクトの権限](docs/agent-ready.ja.md)もご覧ください。

## .NET ライブラリと連携する

設定に `"api": { "projects": ["../src/Library/Library.csproj"] }` を加えます。信頼できる `.slnx` ソリューションも指定可能です。メソッドのオーバーロードは 1 ページにまとまり、null 許容注釈や継承した説明も読めます。コードブロックの言語に `csharp verify` を指定すると、対象ライブラリを参照して[コード例を検証](docs/code-example-verification.ja.md)できます。

原稿の `sharpdeps.symbols` で型を指定するか、本文のインラインコードで既知の型に触れると、ガイドと API ページの双方にリンクが付きます。[型付きコレクション](docs/typed-markdown-collections.ja.md)を使えば、ページやナビゲーションを C# から組み立てられます。

OpenAPI 3.0 / 3.1 の JSON があれば、`"api": { "openapi": ["spec/store.json"] }` を指定します。ガイドから `O:GET /items` で操作を、`O:POST webhook:orderCreated` で Webhook を、`S:Item` でスキーマを参照できます。`.tools/lithosharp api-diff Guide --baseline previous.json` で変更の影響を受ける記事と行番号を確認できます。

英日サイトでは `.tools/lithosharp translation verify Guide --strict` で訳文の欠落や見出し、コード例、シンボルのずれを検査します。[CLI の設定例](docs/cli.ja.md)ではサイドバーのグループと対応する言語を指定しています。

## 対応範囲と制約

- 公開するのは静的ファイルです。リクエストごとのサーバーサイドレンダリングには対応していません。
- OpenAPI の `$ref` は同じ JSON 内で解決します。外部 URL の取得は行いません。
- `csharp verify` は例をコンパイルします。実行するには信頼できる例に対して `test-examples` を明示的に使います。`mcp dist/` は生成済みのファイルを読みます。プロジェクトのビルド、MDX や C# ファクトリの利用は信頼できる入力に限ってください。
- Docusaurus の移行機能は現在の対応範囲を維持します。新しい構文の追加は予定していません。

## 用途に合わせて選ぶ

| 配布物 | 用途 |
| --- | --- |
| [LithoSharp](docs/source-generators.ja.md) | C# によるサイト定義、ソーシャルカード、ソース生成、静的解析、コード修正 |
| [LithoSharp.Tool](src/LithoSharp.Tool/README.ja.md) | ビルド、プレビュー、検査、MCP サーバーと言語サーバーの起動 |
| [LithoSharp.Mdx](docs/mdx.ja.md) | Node.js を使った、信頼できる MDX と React コンポーネントの描画 |
| [LithoSharp.Testing](docs/testing.ja.md) | テスト用にサイトを生成し、ページ、診断、配信ファイルを確認 |
| [VS Code 拡張](extensions/lithosharp-vscode/README.ja.md) | リンクや見出しへの移動、修正の適用、信頼したプロジェクトの MCP 接続 |

サイト内検索では日本語の複合語を検索し、該当する見出しへ直接移動できます。ページが多いサイトでは、必要な索引だけを読み込みます。

## AI アシスタントで LithoSharp の使い方を調べる

このリポジトリでは[ドキュメント一覧](docs/README.ja.md)から調べられます。[公式サイト](https://htkym.github.io/lithosharp/)では [llms.txt](https://htkym.github.io/lithosharp/llms.txt) に Markdown へのリンクが並びます。[llms-index.json](https://htkym.github.io/lithosharp/llms-index.json) を使えば、`title` と `headings` から記事を選べます。このサイトで `WebsiteExamples.HasPublishedVersion` などの API 名を探すときは `title` を検索します。開発ブランチを使う場合は、公開サイトの対象バージョンも確認してください。

たとえば「公開中のサイトを置き換えずに検証するには」と尋ねられたら、索引から [CLIとサイトファクトリ](https://htkym.github.io/lithosharp/reference/ja/cli/index.md)を選び、`url` の本文で `build MyDocs --dry-run` を探します。回答にガイド名と該当の節を添えると、読者が手順を確認できます。索引の `bytes` と `estimatedTokens` を使えば、全文を収めた `llms-full.txt` を読み込む前に必要なページを絞れます。

自分のサイトでも既定で同じファイルが生成されます。公開前に Markdown 版の内容を確認し、不要なら `"agentReady": false` を指定してください。

knowledge-compiler などで管理する OKF バンドルを `bundles` に指定すると、ノートと .NET API の間に相互リンクが付きます。[設計ノートと .NET API をつなぐ](docs/knowledge-network.ja.md)では、SharpDeps で変更の影響を調べ、選んだノートだけを公開する手順を説明します。

設定に `"okf": true` を加えると、OKF 0.3 の知識バンドルも出力します。既存の [Open Knowledge Format バンドル](docs/open-knowledge-format.ja.md)を読み込む場合は、ルートの `index.md` に `okf_version: "0.2"` または `okf_version: "0.3"` と書きます。公開前に補助ファイルの内容と公開条件を確認してください。

## 関連資料

- [クイックスタート](docs/quickstart.ja.md)と[コマンド一覧](docs/cli.ja.md)
- [型付きドキュメント](samples/LithoSharp.DocsSample/README.ja.md)、[ブログ](samples/LithoSharp.Sample/README.ja.md)、[MDX](samples/LithoSharp.MdxSample/README.ja.md)のサンプル
- [公式サイトのソース](site/README.ja.md)、[ドキュメント一覧](docs/README.ja.md)、[変更履歴](CHANGELOG.ja.md)
