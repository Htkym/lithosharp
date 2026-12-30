# 配布とインストール

[English](distribution.md)

このガイドは 6.3 の配布内容を説明します。バージョンを固定する前に [GitHub Releases](https://github.com/Htkym/lithosharp/releases) と [NuGet](https://www.nuget.org/packages/LithoSharp.Tool) で公開状況を確認してください。

## NuGetパッケージ

| パッケージ | 用途 |
|---|---|
| `LithoSharp.Tool` | `dotnet tool install` で CLI をインストールします |
| `LithoSharp` | C# の作成用 API、画像処理、コンパイラーの拡張機能を利用します |
| `LithoSharp.Mdx` | C# プロジェクトに MDX レンダラーを追加します |
| `LithoSharp.Testing` | テストでサイトを生成したり HTML を調べたりします |

```sh
dotnet tool install LithoSharp.Tool --version 6.3.0 --tool-path .tools
.tools/lithosharp --version
.tools/lithosharp init MyDocs
.tools/lithosharp build MyDocs
```

.NET ツールには、対象のフレームワークごとにコンパイラーとカード画像の生成プログラムが同梱されています。.NET 10 版はどちらも .NET 10 で、.NET 11 版はどちらも .NET 11 で動作します。API を抽出するプロジェクトが必要とする SDK も用意してください。

Windows x64 版の `LithoSharp.Tool.6.3.0.win-x64.zip` は新しいディレクトリに展開します。そのディレクトリで PowerShell から `.\lithosharp.exe --version` を実行してください。同梱ファイルは同じアーカイブのものを使います。配布されているファイルは対象リリースで確認してください。

Linux x64 のネイティブ版を使う場合は `LithoSharp.Tool.6.3.0.linux-x64.zip` を展開し、同梱ディレクトリを `lithosharp` の隣に置きます。展開後に実行権限がない場合は CLI に付与します。Markdown サイトは `./lithosharp init MyDocs` と `./lithosharp build MyDocs` で作成できます。C# のコンパイル、API プロジェクト、C# コード例の検査には SDK や同梱の .NET プログラムが必要です。配布物の構成は維持してください。

## MCP で生成済みサイトを検索する

.NET ツールとネイティブ版 CLI はどちらも [MCP と Skills over MCP](agent-ready.ja.md) に対応しています。上の手順で .NET ツールを入れた場合は `.tools/lithosharp mcp MyDocs/dist` で起動します。ネイティブ版を使う場合は `.tools/lithosharp` を実行ファイルのパスに置き換えます。ネイティブ版で生成済みのサイトを検索する場合、SDK も Node.js も不要です。

サーバーは `lithosharp-query` スキルと API の使用例を内蔵しています。スキルをディスクから読み込むクライアントには、ネイティブ版 ZIP の `skills/lithosharp-query/` を使えます。`SKILL.md` と `references/` は一緒にコピーしてください。

## VS Code拡張機能

VS Code で LithoSharp の VSIX をインストールします。拡張機能は `PATH` または `lithosharp.cliPath` にある CLI を起動します。ローカルの `.tools` にインストールし、そのディレクトリにパスを通していない場合は、実行ファイルを明示的に指定します。

## MDXワーカーの復元

Markdown だけのサイトには Node.js は不要です。信頼できる MDX 原稿を使用する場合は、Node.js 24.13.0 で[ワーカーの依存関係](mdx.ja.md)を復元します。ロックファイルとワーカーのソースは同じリリースのものを使います。

## 言語サーバーを個別に使う場合

LSP クライアントから `lithosharp lsp` を起動し、標準入出力で通信するように設定します。初期化の設定や診断については[言語サーバーのガイド](language-server.ja.md)をご覧ください。

## 更新前に起動する CLI を確認する

`.tools/lithosharp capabilities --format json` を実行します。v6.3.0 では `tool.version` と `core.version` は `6.3.0` です。スキーマは `1.0` のままです。CI と VS Code 拡張 0.8.1 の両方で同じ実行ファイルを指定します。v5 の個別パッケージは[移行表](migration-6.0.ja.md)に沿って整理します。
