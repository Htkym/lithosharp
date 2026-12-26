---
title: 型付きコンテンツと参照
supported_version: "6.1"
---

タイトルと本文以外の情報を検査する場合は、C# のモデルを使えます。このサイトでは、英語と日本語の実例に共通の `ExampleFrontMatter` を定義しています。

## 入力項目を定義する

`LithoSharp` パッケージを追加し、Markdown 原稿を `AdditionalFiles` としてコンパイラーに渡します。ファイルごとに `LithoSharpCollection`、`LithoSharpId`、`LithoSharpRoute` を指定します。部分クラスに `StaticContentCollection` を付けると、カタログとバインダーが生成されます。

このサイトの実例ではタイトルと言語を必須とし、公開する原稿には対応バージョンの記入も求めます。[C# のモデル](https://github.com/Htkym/lithosharp/blob/main/site/WebsiteModels.cs)と[公開した実例](/examples/ja/typed-content/)を比較できます。

## コレクションをページに変換する

`MarkdownContentCollectionLoader<T>.FromCatalog` はカタログを読み、生成されたバインダーを呼び出します。読み込み結果を確認してからコレクションを使用します。本文の取得方法と公開判定の基準時刻を `ToPages` に渡し、返された原稿を `DocsSite.Pages` に追加します。

実例のページには `csharp verify` のコードフェンスがあります。公開前にコンパイラーが指定された C# ファイルを読み込んで検査します。実例のテストも同じソースをコンパイルします。

## バインドエラーの原因を探す

公開する例には `supported_version` が必要です。値が合わないと報告されたら、元の YAML とモデルを照合し、修正して再ビルドします。[条件付きの必須項目](/reference/ja/semantic-constraints/)では下書きを公開するときの検査を説明します。
