# LithoSharp.DocsSample

English | [日本語](https://github.com/Htkym/lithosharp/blob/main/samples/LithoSharp.DocsSample/README.ja.md)

This example combines ordinary Markdown under `content/` with a catalog generated from the articles under `typed-content/`.

## Run it

Run the following commands from the repository root with the pinned SDK and .NET 10 runtime installed.

```sh
cd samples/LithoSharp.DocsSample
dotnet run -c Release -f net10.0
```

Open `dist/` to inspect the output. From the sample directory you can also use LithoSharp 6.0.0 to build and preview the same factory.

```sh
lithosharp build LithoSharp.DocsSample.csproj
lithosharp serve LithoSharp.DocsSample.csproj
```

## From a C# model to checked output

[SampleModels.cs](SampleModels.cs) defines the article fields in `ArticleFrontMatter`. [SiteFactory.cs](SiteFactory.cs) selects the articles by publication date, environment and draft status. It uses 2026-09-08 UTC so the same articles appear on each run. [MarkdownComponents.cs](MarkdownComponents.cs) reads the version badge attributes and returns an `HtmlNode`.

After building, check the files in `dist/` with the sample's default base URL.

```sh
lithosharp verify-dist -o dist --base-url https://example.com/
```

The repo uses project references for development. For a separate project, follow the [typed collection guide](https://github.com/Htkym/lithosharp/blob/main/docs/typed-markdown-collections.md).

## Compare both input paths

Edit `content/introduction.md` and one file under `typed-content/`. Open both pages from the menu after the build. Compare the Markdown mirrors in `dist/` and check the entry for each page in `llms-index.json`.
