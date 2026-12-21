# LithoSharp.Testing

[English](https://github.com/Htkym/lithosharp/blob/main/src/LithoSharp.Testing/README.md) | 日本語

テストプロジェクトで `dotnet add package LithoSharp.Testing --version 6.0.0` を実行します。`SiteTestHost` は一時ディレクトリにサイトを生成し、破棄時にディレクトリを削除します。

```csharp
using LithoSharp;
using LithoSharp.Testing;

var site = new DocsSite
{
    Pages = [new GuideSource("setup.md", "# Setup\n\n## Install\n\nRun the installer.")]
};
await using var host = await SiteTestHost.CreateAsync(site);
host.AssertSucceeded();
host.AssertRoute("/setup.html", "setup.html");
host.AssertArtifact("setup.md");
using var page = await host.OpenPageAsync("/setup.html");
page.AssertText("h1", "Setup");
page.AssertLink("#install");
```

信頼できるファクトリを通して検証するには `SiteTestHost.CreateAsync(factory, context)` を使います。コンポーネントだけを確認する場合は `SiteTestDocument.Render(node)` で `HtmlNode` からスナップショットを作成できます。スナップショットの取得時に JavaScript の実行や外部ファイルの取得は行いません。[サイトのテスト](https://github.com/Htkym/lithosharp/blob/main/docs/testing.ja.md)もご覧ください。
