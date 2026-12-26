---
title: 文書、言語、検索
supported_version: "6.1"
---

サイトの既定言語は `site.language` で指定します。C# のファクトリでは、ページごとに `GuideSource.Language` を設定できます。このサイトでは `en/quickstart/` と `ja/quickstart/` にそれぞれ原稿があります。言語の切り替えには、両方の原稿に共通する文書 ID を使います。

## ナビゲーションとアンカー

`DocsSite.Navigation` は、現在の URL と言語、各ページの公開先を受け取ります。メニューはページをコレクションごとにまとめます。`HtmlNode` を使い、現在のページに印を付け、所属するグループを開き、翻訳先へのリンクを表示します。

`## 準備 {#setup}` と書くと、その見出しのアンカーを `setup` に固定できます。既存の文書を移すときは、`GuideSource.AnchorAliases` で旧 ID を新しいアンカーに対応付けます。リンク先がない場合は生成時に検出されます。

## 検索

`template.enableHeaderSearch` を `true` にすると、公開した記事の中から検索結果に一致する節を開けます。多言語サイトでは、それぞれの言語で見出しを検索し、公開先の URL から目的の節に移動できることを確認してください。

## 翻訳後も同じ節を開けるようにする

日英両方のインストール手順に `{#install}` のような共通の ID を指定し、それぞれの URL を確認します。ページのパスで表示言語を、`#install` で節を選べます。

## 言語とグループを設定する

JSON の `sidebar` にグループを表示順に並べ、`locales` に言語と原稿のプレフィックスを指定します。対応する訳文があるページにだけ言語切替が表示されます。[設定例](/reference/ja/cli/)を確認できます。

`lithosharp translation verify --strict` は訳文の欠落、見出し、コード例、API シンボルのずれを報告します。確認した原稿の組み合わせを保存するには `lithosharp translation record` を実行します。
