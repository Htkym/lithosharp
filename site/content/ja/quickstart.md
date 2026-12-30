---
title: 最初のドキュメントサイトを作る
supported_version: "6.3"
---

設定ファイルと Markdown 原稿を 1 つずつ用意して、サイトを作成します。

## 準備するもの

.NET ツールを使う場合は .NET 10 または 11 の SDK をインストールし、空の作業ディレクトリを用意します。以下の例はバージョン 6.3.0 が対象です。公開状況は [NuGet](https://www.nuget.org/packages/LithoSharp.Tool) で確認できます。

## インストールしてサイトを作成する

```sh
dotnet tool install LithoSharp.Tool --version 6.3.0 --tool-path .tools
.tools/lithosharp init MyDocs
```

Windows の実行ファイルは `.tools/lithosharp.exe` です。CLI が `MyDocs/lithosharp.json` と `MyDocs/content/welcome.md` を作成します。

## 最初のページを編集する

`welcome.md` の内容を次の例に置き換えます。

```markdown
# はじめに

ドキュメントサイトへようこそ。

## 最初の作業

この行を書き換えて保存します。
```

先頭の見出しがページのタイトルになります。目次には「最初の作業」から表示されます。

## ビルドしてプレビューする

```sh
.tools/lithosharp build MyDocs
.tools/lithosharp serve MyDocs --port 4317
```

[プレビュー](http://localhost:4317/welcome.html)を開き、原稿を編集して保存したときに変更が反映されることを確認します。サーバーは Ctrl+C で停止できます。

## 公開の準備をする

`lithosharp.json` の `site.title` と `site.baseUrl` を公開先に合わせます。URL には `https://example.org/manual/` のようにサブディレクトリも含めてください。もう一度ビルドし、`MyDocs/dist` の内容を公開します。

## 次のステップ

[型付きコンテンツ](typed-content.md)、[エディター](tooling.md)、[公開前の検査](operations.md)の手順もご覧ください。

## アップロードするファイルを確認する

`MyDocs/dist/llms.txt` を開き、最初の記事の Markdown へのリンクを探します。公開先 URL を設定したら `.tools/lithosharp build MyDocs --dry-run` で変更を検査します。アップロードするファイルを更新するには通常のビルドを実行します。
