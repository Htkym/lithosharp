---
title: 型付きコンテンツの例
locale: ja
status: Published
supported_version: "6.1"
---
# 型付きコンテンツの例

表示するコードは、このサイトと、明示的に対応付けたテストプロジェクトがコンパイルするソースから取り込みます。
[HasPublishedVersion](../../../api/ja/M-LithoSharp.Website.Examples.WebsiteExamples.HasPublishedVersion-c2e3a4b41e3d/) を呼び出します。

```csharp verify file="../../examples/source/WebsiteExamples.cs"
```

:::component name="version-badge" version="6.1"
:::

公開ページを表す `HasPublishedVersion(false, "6.1")` は `true` を返します。バージョンに `null` を渡すと `false` です。下書きの場合はバージョンを省略できます。
