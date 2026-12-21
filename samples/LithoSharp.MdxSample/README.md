# LithoSharp.MdxSample

English | [日本語](https://github.com/Htkym/lithosharp/blob/main/samples/LithoSharp.MdxSample/README.ja.md)

Render static and interactive MDX pages through the same `DocsSite`. Use the pinned SDK, .NET 10 runtime and Node.js 24.13.0. These commands run trusted code from the repository.

```sh
npm ci --prefix src/LithoSharp.Mdx/worker --ignore-scripts --no-audit --no-fund
cd samples/LithoSharp.MdxSample
dotnet run -c Release -f net10.0
```

The [factory](SiteFactory.cs) selects the repository worker and publishes clean URLs under `/guide/`. To preview with LithoSharp 6.0.0, use the following commands in the sample directory.

```sh
lithosharp build LithoSharp.MdxSample.csproj
lithosharp serve LithoSharp.MdxSample.csproj
```

See the [MDX guide](https://github.com/Htkym/lithosharp/blob/main/docs/mdx.md) for imports, interactive components, static fallbacks and worker setup.
