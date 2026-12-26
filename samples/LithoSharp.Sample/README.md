# LithoSharp.Sample

English | [日本語](https://github.com/Htkym/lithosharp/blob/main/samples/LithoSharp.Sample/README.ja.md)

[BlogSampleFactory](SiteFactory.cs) builds a Markdown blog with `BlogSiteTemplate` and header search. Run this from the repository root with the pinned SDK and .NET 10 runtime.

```sh
cd samples/LithoSharp.Sample
dotnet run -c Release -f net10.0
```

Edit `content/` and inspect the generated HTML, social cards and Markdown mirrors under `dist/`. To preview edits with LithoSharp 6.1.0, run the following commands from this directory.

```sh
lithosharp build LithoSharp.Sample.csproj
lithosharp serve LithoSharp.Sample.csproj
```

For a Markdown blog without a project file, use `lithosharp init` and set `"blog": true` in `lithosharp.json`. Set `"routePrefix": "posts"` to retain the old URL prefix. See the [migration guide](https://github.com/Htkym/lithosharp/blob/main/docs/migration-6.0.md).

## Check the blog listing

Change the title in `content/welcome.md`. After rebuilding, find the new title on the home page and in `llms-index.json`. Follow the link on the home page to verify that the existing post address still works.
