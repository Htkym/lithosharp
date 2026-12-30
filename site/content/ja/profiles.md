---
title: Markdown プロファイルを選んで部品を表示する
supported_version: "6.3"
---

ドキュメントの描画に使うパーサーは Syntamark 4.1.0 です。見出し、リンク、表、コード、脚注、コンポーネントの指定を構造化したノードに変換します。先頭の H1 を文書のタイトルとして利用できます。[^title]

## バージョンを表示する

このページには次の指定があります。コードの下にあるバージョン表示が、実際の出力です。

```markdown
:::component name="version-badge" version="6.3"
:::
```

:::component name="version-badge" version="6.3"
:::

`WebsiteComponents.Render` は登録名を確認し、属性を `GeneratedBadges.Binder` に渡します。バインダーは必須の `Version` プロパティを検査します。名前が未登録の場合や値が不正な場合は、生成が停止します。コンポーネントが返す `HtmlNode` はテキストをエンコードします。

## 見出しの名前を変えてもリンクを維持する

`## 導入 {#setup}` と書き、`#setup` を参照します。表示名を「CLI の導入」に変えても ID を維持します。同名の見出しを移行するときは [Syntamark 4 の見出し解決](/reference/ja/syntamark-contracts/)を確認してください。

[^title]: `stripLeadingH1` が有効な場合、先頭の H1 は本文と目次から省かれます。
