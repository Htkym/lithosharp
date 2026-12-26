# LithoSharp.MdxSample

English | [日本語](https://github.com/Htkym/lithosharp/blob/main/samples/LithoSharp.MdxSample/README.ja.md)

Render static and interactive MDX pages through the same `DocsSite`. Use the pinned SDK, .NET 10 runtime and Node.js 24.13.0. These commands run trusted code from the repository.

```sh
npm ci --prefix src/LithoSharp.Mdx/worker --ignore-scripts --no-audit --no-fund
cd samples/LithoSharp.MdxSample
dotnet run -c Release -f net10.0
```

The [factory](SiteFactory.cs) reads `content/` and writes `dist/` in the sample directory, even when you run `dotnet run --project samples/LithoSharp.MdxSample -c Release` from the repository root. Open `/guide/static/` to follow the links to full-page and selective hydration. To preview with LithoSharp 6.1.0, run these commands in the sample directory.

```sh
lithosharp build LithoSharp.MdxSample.csproj
lithosharp serve LithoSharp.MdxSample.csproj
```

## Browser examples

Run `dotnet run -c Release -- --browser-demo` to build additional examples for a host mounted at `/sub/`. The default site uses no service worker or analytics.

| Output | Behavior |
| --- | --- |
| `.artifacts/plain` | Shared navigation and MDX hydration under a subpath |
| `.artifacts/current` | Offline content and an optional page view button |
| `.artifacts/next` | An offline update the reader can activate |
| `.artifacts/retired` | A worker that removes this site's caches and unregisters itself |

The [demo](BrowserDemo.cs) generates a cache manifest from a staging build. Serve successive versions at the same HTTPS or localhost address. The page view button sends only the path to `/sub/metrics` while enabled. The browser test intercepts this request. A static server alone cannot collect it.

After installing the browser fixture dependencies and Playwright Chromium and Firefox, run `./eng/Test-MdxBrowser.ps1` from the repository root with PowerShell. The test uses the Release build. It checks static pages and navigation under a strict content security policy. The editable playground runs separately because its sandboxed frame evaluates the submitted JavaScript.

See the [MDX guide](https://github.com/Htkym/lithosharp/blob/main/docs/mdx.md) for imports, interactive components, static fallbacks and worker setup.

## Try the interactive page

Open `/guide/interactive/`, increment the counter from 3 to 4 and switch the language tab. Reload the page with the resulting query string. This tests browser code as well as the server-rendered text.
