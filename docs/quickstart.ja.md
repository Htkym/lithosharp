# はじめての Markdown サイト

[English](quickstart.md)

この手順では小さな Markdown サイトを作成し、原稿内のリンクを検査して、見出しの変更をプレビューします。新しい作業ディレクトリを用意してください。既存サイトには [6.2 からの更新手順](migration-6.3.ja.md)、[6.1 からの更新手順](migration-6.2.ja.md)、[6.0 からの更新手順](migration-6.1.ja.md)と [5.x からの移行手順](migration-6.0.ja.md)があります。

## Markdown サイトを作る

ネイティブ版の CLI を使うか、.NET 10 または 11 の SDK で .NET ツールをインストールします。次の例ではローカルにツールをインストールします。対象は 6.3.0 です。インストール前に[配布状況](distribution.ja.md)を確認してください。

```sh
dotnet tool install LithoSharp.Tool --version 6.3.0 --tool-path .tools
.tools/lithosharp init MyDocs
```

Windows では `.tools/lithosharp.exe` を使います。`MyDocs/lithosharp.json` と `MyDocs/content/welcome.md` が生成されます。必要に応じて、後から C# モデルによる型の検査を追加できます。

## Markdown で別のページの見出しへリンクする

`MyDocs/lithosharp.json` の `site.title` を設定します。手元で試す間は `site.baseUrl` を `https://example.com/` のままにします。`MyDocs/content/welcome.md` を次の Markdown に置き換えます。

```markdown
# ようこそ

[準備の手順](setup.md#インストール)を確認します。

## 最初の編集

ページを保存するとプレビューが更新されます。
```

次に `MyDocs/content/setup.md` を作成します。

```markdown
# 準備

## インストール

最初のプロジェクトを作成する前に CLI をインストールします。
```

C# プロジェクトではタイトルや公開日などのメタデータを必須にできます。[型付きサンプル](../samples/LithoSharp.DocsSample/README.ja.md)に例があります。

## HTML の生成結果を確認する

```sh
.tools/lithosharp build MyDocs
```

`MyDocs/dist/welcome.html` を確認します。ページのタイトルは 1 つで、目次は「最初の編集」から始まります。リンク先は `/setup.html#インストール` になります。原稿のリンクを `setup.md#存在しない見出し` に変えて試すと、ビルドがリンク先の誤りを報告し、前回の出力はそのまま残ります。確認後にリンクを元に戻します。

リンクを修正したら、次のコマンドで結果を検査します。`--dry-run` は `dist/` を置き換えません。

```sh
.tools/lithosharp build MyDocs --dry-run --format json
```

## AI アシスタントにガイドの内容を尋ねる

作業ディレクトリで [MCP クライアント](agent-ready.ja.md)から `.tools/lithosharp mcp MyDocs/dist` を起動します。「最初に何をインストールしますか。インストールの節を引用してください」と尋ね、回答に `setup.html#インストール` へのリンクがあることを確認します。Skills over MCP に対応したクライアントは `lithosharp-query` を読み込んで、検索結果から原文をたどれます。

## 生成した参照を使う

[型付きコレクション](typed-markdown-collections.ja.md)を使う場合は、生成された C# の参照からコンパイル時に割り当てた公開先を取得できます。通常の Markdown リンクには原稿のファイル名を使います。どちらも、描画時にページの公開 URL に解決されます。

## ビルド、検査、プレビュー

```sh
.tools/lithosharp serve MyDocs --port 4317
```

[最初のページ](http://localhost:4317/welcome.html)を開き、段落を編集して保存します。Ctrl+C でサーバーを停止します。プレビューの内容はメモリ上にあるため、配信前に再度ビルドしてください。

## このDocsプロジェクトのCI

配信する候補は 1 回のコマンドで生成と検査を行えます。

```sh
.tools/lithosharp build MyDocs --emit-deploy-manifest deploy.json
```

検査だけを行うジョブでは `build MyDocs --dry-run` を使います。マニフェストとビルドの状態は配信先の外に置きます。

## MDX で操作できる部品を追加する

通常の Markdown には Node.js は不要です。操作できるページには[追加の MDX ワーカー](mdx.ja.md)を使います。信頼できる原稿を描画する前に、依存関係を確認して明示的に復元します。

## 本番出力

`site.baseUrl` に配信先のパスを含む公開 URL を指定します。たとえば `https://example.org/manual/` に公開する場合は、URL に `/manual/` を含めます。再度ビルドし、`MyDocs/dist/` の内容を公開してください。転送後は [verify-dist](generated-output-checks.ja.md) で既存のコピーを検査できます。

## 使用例と次の手順

- [C# のファクトリを共有する](cli.ja.md)
- [Docs テンプレートを調整する](docs-template.ja.md)
- [VS Code を設定する](../extensions/lithosharp-vscode/README.ja.md)
- [生成物の互換性を確認する](compatibility-contract.ja.md)
