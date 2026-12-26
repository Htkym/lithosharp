# LithoSharp.Mdx

English | [日本語](https://github.com/Htkym/lithosharp/blob/main/src/LithoSharp.Mdx/README.ja.md)

Use `MdxRenderer` to render trusted MDX and React in a `DocsSite`. Markdown pages continue to use Syntamark 4.0.1.

```sh
dotnet add package LithoSharp.Mdx --version 6.1.0
lithosharp restore-mdx path/to/worker
```

Use the worker shipped with the matching package and Node.js 24.13.0. Restore reads the worker lockfile and disables npm lifecycle scripts by default. Trusted MDX imports and plugins can execute code at build time.

In a C# factory, set `Renderer = new MdxRenderer(workerDirectory)`. Keep imported Markdown partials under an underscore-prefixed path. Rendered headings, links and components enter the same site pipeline as Markdown, including section search and the plain Markdown fallback for Agent Ready and OKF.

See [MDX setup](https://github.com/Htkym/lithosharp/blob/main/docs/mdx.md) and the [working example](https://github.com/Htkym/lithosharp/blob/main/samples/LithoSharp.MdxSample/README.md).

## Choose which pages need MDX

Keep ordinary guides in `.md` files. Move a page to `.mdx` when it imports a component or needs JSX. For a first deployment, compare a static page with a counter from the [MDX sample](https://github.com/Htkym/lithosharp/blob/main/samples/LithoSharp.MdxSample/README.md) and test the counter after the scripts load.

When calling `MdxRenderer` directly from C#, declare `await using var renderer = new MdxRenderer(workerDirectory);` and keep it alive until the build finishes. A factory that returns a renderer to the CLI must leave it available after `ISiteFactory.CreateAsync` returns.
