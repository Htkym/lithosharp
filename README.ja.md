# LithoSharp

[![build](https://github.com/Htkym/lithosharp/actions/workflows/build.yml/badge.svg)](https://github.com/Htkym/lithosharp/actions/workflows/build.yml)
[![NuGet](https://img.shields.io/nuget/v/LithoSharp.svg)](https://www.nuget.org/packages/LithoSharp)

[English](README.md) | 日本語

LithoSharp は Markdown 原稿と設定ファイル 1 つで使える静的サイトジェネレーターです。公開前に、内部リンクの参照先となるページや見出しが存在するかを調べます。.NET プロジェクトを指定すると、API リファレンスを生成し、ガイドに載せた C# のコード例をコンパイルできます。

この手順の対象は **LithoSharp 6.0.0** です。インストール前に[配布状況](docs/distribution.ja.md)をご確認ください。既存のサイトをお使いの場合は、[v6 への移行手順](docs/migration-6.0.ja.md)をご覧ください。

## ガイドを公開する

Markdown のサイトにはネイティブ版の `lithosharp` を使えます。ここでは .NET 10 または 11 の SDK で、作業ディレクトリに .NET ツールをインストールします。

```sh
dotnet tool install LithoSharp.Tool --version 6.0.0 --tool-path .tools
.tools/lithosharp init Guide
.tools/lithosharp build Guide
.tools/lithosharp serve Guide
```

Windows での実行ファイルは `.tools/lithosharp.exe` です。`Guide/content/welcome.md` を編集して保存すると、プレビューが更新されます。先頭の H1 はページタイトルになり、見出しへのリンクもそのまま使えます。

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

| 作業 | コマンド |
| --- | --- |
| 公開前に検証だけを行う | `lithosharp build Guide --dry-run` |
| パス、サイズ、MIME タイプ、SHA-256 を記録する | `lithosharp build Guide --emit-deploy-manifest deploy.json` |
| 生成済みの配信ディレクトリを検査する | `lithosharp verify-dist -o Guide/dist --base-url https://example.org/help/` |

## .NET ライブラリと連携する

設定に `"api": { "projects": ["../src/Library/Library.csproj"] }` を加えます。信頼できる `.slnx` ソリューションも指定可能です。メソッドのオーバーロードは 1 ページにまとまり、null 許容注釈や継承した説明も読めます。コードブロックの言語に `csharp verify` を指定すると、対象ライブラリを参照して[コード例を検証](docs/code-example-verification.ja.md)できます。

原稿の `sharpdeps.symbols` で型を指定するか、本文のインラインコードで既知の型に触れると、ガイドと API ページの双方にリンクが付きます。[型付きコレクション](docs/typed-markdown-collections.ja.md)を使えば、ページやナビゲーションを C# から組み立てられます。

## 用途に合わせて選ぶ

| 配布物 | 用途 |
| --- | --- |
| [LithoSharp](docs/source-generators.ja.md) | C# によるサイト定義、ソーシャルカード、ソース生成、静的解析、コード修正 |
| [LithoSharp.Tool](src/LithoSharp.Tool/README.ja.md) | ビルド、プレビュー、検査、言語サーバーの起動 |
| [LithoSharp.Mdx](docs/mdx.ja.md) | Node.js を使った、信頼できる MDX と React コンポーネントの描画 |
| [LithoSharp.Testing](docs/testing.ja.md) | テスト用にサイトを生成し、ページ、診断、配信ファイルを確認 |
| [VS Code 拡張](extensions/lithosharp-vscode/README.ja.md) | リンクや見出しへの移動、診断の確認、校正結果の反映 |

サイト内検索では日本語の複合語を検索し、該当する見出しへ直接移動できます。ページが多いサイトでは、必要な索引だけを読み込みます。

[Agent Ready](docs/agent-ready.ja.md) は Markdown 版の各ページと `llms.txt`、`llms-full.txt` を生成します。機械可読の索引には、サイズ、推定トークン数、見出し、関連シンボルを記録します。

設定に `"okf": true` を加えると、知識バンドルも出力します。既存の [Open Knowledge Format バンドル](docs/open-knowledge-format.ja.md)を読み込む場合は、ルートの `index.md` に `okf_version: "0.2"` または `okf_version: "0.3"` と書きます。公開前に補助ファイルの内容と公開条件を確認してください。

## 関連資料

- [クイックスタート](docs/quickstart.ja.md)と[コマンド一覧](docs/cli.ja.md)
- [型付きドキュメント](samples/LithoSharp.DocsSample/README.ja.md)、[ブログ](samples/LithoSharp.Sample/README.ja.md)、[MDX](samples/LithoSharp.MdxSample/README.ja.md)のサンプル
- [公式サイトのソース](site/README.ja.md)、[ドキュメント一覧](docs/README.ja.md)、[変更履歴](CHANGELOG.ja.md)
