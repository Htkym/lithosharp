# LithoSharp.DocsSample

English | [日本語](https://github.com/Htkym/lithosharp/blob/main/samples/LithoSharp.DocsSample/README.ja.md)

This example combines ordinary Markdown under `content/` and a generated catalog under `typed-content/`. Run the following commands from the repository root with the pinned SDK and .NET 10 runtime installed.

```sh
cd samples/LithoSharp.DocsSample
dotnet run -c Release -f net10.0
```

Open `dist/` to inspect the output. From the sample directory you can also use LithoSharp 6.0.0 to build and preview the same factory.

```sh
lithosharp build LithoSharp.DocsSample.csproj
lithosharp serve LithoSharp.DocsSample.csproj
```

[SiteFactory.cs](SiteFactory.cs) maps front matter to publication dates, environments and draft visibility. The example uses 2026-09-08 UTC so the same articles appear on each run. [MarkdownComponents.cs](MarkdownComponents.cs) binds a version badge and renders an `HtmlNode`. The repo uses project references for development. For a separate project, follow the [typed collection guide](https://github.com/Htkym/lithosharp/blob/main/docs/typed-markdown-collections.md).
