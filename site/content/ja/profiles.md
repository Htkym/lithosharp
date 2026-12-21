---
title: Markdown とコンポーネント
supported_version: "6.0"
---

ドキュメントの描画に使うパーサーは Syntamark 4.0.1 です。見出し、リンク、表、コード、脚注、コンポーネントの指定を構造化したノードに変換します。先頭の H1 を文書のタイトルとして利用できます。[^title]

## バージョンを表示する

このページには次の指定があります。コードの下にあるバージョン表示が、実際の出力です。

```markdown
:::component name="version-badge" version="6.0"
:::
```

:::component name="version-badge" version="6.0"
:::

`WebsiteComponents.Render` は登録名を確認し、属性を `GeneratedBadges.Binder` に渡します。バインダーは必須の `Version` プロパティを検査します。名前が未登録の場合や値が不正な場合は、生成が停止します。コンポーネントが返す `HtmlNode` はテキストをエンコードします。

[^title]: `stripLeadingH1` が有効な場合、先頭の H1 は本文と目次から省かれます。
