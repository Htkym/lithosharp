# Testing v2 のスナップショットとクエリの契約

[English](Testing-v2-api.md)

`LithoSharp.Testing` のスナップショット API では HTML を読み取り専用で参照できます。サイト全体を対象にする場合は[サイトのテスト](testing.ja.md)を、個別の部品を対象にする場合はノードの直接描画を使います。

```csharp
using LithoSharp;
using LithoSharp.Testing;

using var document = SiteTestDocument.Render(
    new HtmlNode("a", "Read & write").With(("href", "/guide/")));
document.AssertAttribute("a", "href", "/guide/");
document.AssertText("a", "Read & write");
```

## 所有とデータ

`SiteTestDocument` がスナップショットと、そこから取得した要素を所有します。`using` の範囲内で検索し、検査後に文書を破棄します。破棄後に参照すると `ObjectDisposedException` が発生します。

`Snapshot.Title` は文書のタイトルを、`TextContent` は復号したテキストを返します。テキストにはスクリプトやスタイルも含まれます。本文だけが必要な場合は記事の領域を検索してください。HTML の構造を補うために作成されたノードには原文の位置がない場合があります。

## 対応するセレクターとエラー

`Query("article h1")` は最初の一致要素を返し、該当する要素がなければ `null` を返します。`QueryAll("main > article a[href]")` は一致要素を重複なくツリー順で返します。属性は `GetAttribute("href")`、子要素は `Children` で取得します。

セレクターの対応範囲には制限があります。構文が不正な場合は `HtmlSelectorSyntaxException`、未対応の機能を指定した場合は `HtmlSelectorUnsupportedException` が発生します。アサーションで一致要素がなければ `SiteTestException` が発生します。文字列の解析ではスクリプトやブラウザーのレイアウトを検査できません。

## 移行

変更可能な DOM を参照していた箇所は `page.Snapshot.Query` と `QueryAll` に移します。v6 のコンポーネントは `SiteTestDocument.Render(HtmlNode)` を使うか、ページを生成して `OpenPageAsync` で開きます。生成済みのディレクトリは `lithosharp verify-dist` で検査できます。

## ナビゲーションの検査に使うクエリを選ぶ

最初のタイトルを調べるには `Snapshot.Query("article h1")` を使います。タイトルの重複を検出したい場合は `Snapshot.QueryAll("article h1")` の件数を確認します。先頭の要素だけを確認すると 2 件目の見出しを見落とします。
