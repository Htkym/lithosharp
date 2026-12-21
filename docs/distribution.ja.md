# 配布とインストール

[English](distribution.md)

このガイドは 6.0 の配布内容を説明します。バージョンを固定する前に [GitHub Releases](https://github.com/Htkym/lithosharp/releases) と [NuGet](https://www.nuget.org/packages/LithoSharp.Tool) で公開状況を確認してください。

## NuGetパッケージ

| パッケージ | 用途 |
|---|---|
| `LithoSharp.Tool` | `dotnet tool install` で CLI をインストールします |
| `LithoSharp` | C# の作成用 API、画像処理、コンパイラーの拡張機能を利用します |
| `LithoSharp.Mdx` | C# プロジェクトに MDX レンダラーを追加します |
| `LithoSharp.Testing` | テストでサイトを生成したり HTML を調べたりします |

```sh
dotnet tool install LithoSharp.Tool --version 6.0.0 --tool-path .tools
.tools/lithosharp --version
.tools/lithosharp init MyDocs
.tools/lithosharp build MyDocs
```

Linux x64 のネイティブ版を使う場合は `LithoSharp.Tool.6.0.0.linux-x64.zip` を展開し、同梱ディレクトリを `lithosharp` の隣に置きます。展開後に実行権限がない場合は CLI に付与します。Markdown サイトは `./lithosharp init MyDocs` と `./lithosharp build MyDocs` で作成できます。C# のコンパイル、API プロジェクト、C# コード例の検査には SDK や同梱の .NET プログラムが必要です。配布物の構成は維持してください。

## VS Code拡張機能

VS Code で LithoSharp の VSIX をインストールします。拡張機能は `PATH` または `lithosharp.cliPath` にある CLI を起動します。ローカルの `.tools` にインストールし、そのディレクトリにパスを通していない場合は、実行ファイルを明示的に指定します。

## MDXワーカーの復元

Markdown だけのサイトには Node.js は不要です。信頼できる MDX 原稿を使用する場合は、Node.js 24.13.0 で[ワーカーの依存関係](mdx.ja.md)を復元します。ロックファイルとワーカーのソースは同じリリースのものを使います。

## 言語サーバーを個別に使う場合

LSP クライアントから `lithosharp lsp` を起動し、標準入出力で通信するように設定します。初期化の設定や診断については[言語サーバーのガイド](language-server.ja.md)をご覧ください。
