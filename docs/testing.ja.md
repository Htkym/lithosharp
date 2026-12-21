# サイトのテスト

[English](testing.md)

テストプロジェクトから `LithoSharp.Testing` を参照します。生成処理を含めて検査するときは一時ホストを、既存の HTML 文字列や `HtmlNode` を検査するときは文書のスナップショットを使います。

## 生成したページをテストする

```csharp
using LithoSharp;
using LithoSharp.Testing;

var site = new DocsSite
{
    Pages = [new GuideSource("welcome.md", "# Welcome\n\n## Next steps\n\nRead the manual.")]
};
await using var host = await SiteTestHost.CreateAsync(site);
host.AssertSucceeded();
host.AssertRoute("/welcome.html", "welcome.html");
using var page = await host.OpenPageAsync("/welcome.html");
page.AssertText("article h1", "Welcome");
page.AssertLink("#next-steps");
```

ホストは独立したディレクトリにサイトを生成します。開いたページを閉じてから、ホストを非同期で破棄します。ファクトリを使うプロジェクトでは `SiteTestHost.CreateAsync(factory, new SiteFactoryContext(projectDirectory))` を呼び出します。原稿や生成済みカタログ、描画に必要なコンポーネントはプロジェクトで用意します。

公開されないページ、ファイル、診断も検査できます。ファイルを読む前に生成が成功したことを確認してください。生成に失敗するケースは別のテストで扱い、実際の診断や例外を確認します。

## コンポーネントをテストする

```csharp
using LithoSharp;
using LithoSharp.Testing;

using var document = SiteTestDocument.Render(
    new HtmlNode("a", "Read & write").With(("href", "/guide/")));
document.AssertAttribute("a", "href", "/guide/");
document.AssertText("a", "Read & write");
```

既存の HTML を検査するときは `SiteTestDocument.Parse(html)` を使います。現在のツリーは `Snapshot` から検索します。所有期間、セレクター、移行については[スナップショットの仕様](Testing-v2-api.ja.md)を参照してください。

## 配信先を確認する

公開先のサブディレクトリ、存在しない記事、旧アンカー、各言語のページをテストに含めます。転送したファイルは [verify-dist](generated-output-checks.ja.md) で検査します。キーボードのフォーカス、サイト内検索、対話型コンポーネントはブラウザーで動作を確かめます。

## v6 の公開処理を検査する

一時プロジェクトに正しいページを作り、ビルド後のファイルを保存します。原稿に存在しない見出しへのリンクを追加し、診断と前回の出力が残っていることを確認します。リンクを直して本文を変更し、再ビルドで変更が公開されることを確かめます。[CLI での確認手順](golden-path.ja.md)も参照してください。
