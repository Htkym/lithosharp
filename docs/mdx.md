# MDX and documentation sites

[日本語](mdx.ja.md)

`LithoSharp.Mdx` provides an optional `MdxRenderer` for a `DocsSite`. Use normal Markdown for static prose. Add `.mdx` when a page needs JSX, React components or interactive examples.

## Start a site

Run `lithosharp init MyDocs`. Before building an MDX page, install Node.js 24.13.0 and npm 11.6.2. The worker locks MDX 3.1.1, React 19.3.1 and esbuild 0.28.2. Use the worker directory that belongs to the actual CLI or project.

```sh
lithosharp restore-mdx path/to/worker
lithosharp build MyDocs
```

The directory contains `package-lock.json`, `worker.mjs` and `render.mjs`. The CLI runs npm with lifecycle scripts disabled unless you explicitly pass `--allow-scripts`. Review packages before allowing scripts. A C# factory can set `Renderer = new MdxRenderer(workerDirectory, nodeExecutable)`. See [the sample factory](../samples/LithoSharp.MdxSample/SiteFactory.cs).

## Markdown and MDX analysis boundaries

Ordinary Markdown uses the built-in renderer. The MDX worker compiles trusted JSX and modules. The editor's syntax analysis has a smaller scope than the build. It cannot establish whether every imported module will execute correctly.

## Author content

Create `content/tabs.mdx`.

```mdx
---
title: Example tabs
---
import Tabs from '@theme/Tabs'
import TabItem from '@theme/TabItem'

## Choose a language

<Tabs>
  <TabItem value="en" label="English">Hello</TabItem>
  <TabItem value="ja" label="日本語">こんにちは</TabItem>
</Tabs>
```

Use relative imports for project components. Share the locked React version. Avoid importing a private React implementation or resolving multiple independent copies.

## Docusaurus compatibility

The worker includes compatibility components such as `@theme/Tabs` and `@theme/TabItem`. Test their layout, keyboard behavior and URL state. A [Docusaurus conversion report](docusaurus-migration.md) identifies syntax that needs manual work.

## Browser ownership and public data

Server-rendered HTML and any props serialized for the browser are public. Keep secrets out of components, imports and props. An island can activate a single component while leaving the surrounding article static. Arbitrary expressions may require page hydration.

## Documentation, search and extensions

Configure routes, headings, navigation, local search and API projects on `DocsSite`. The worker returns structured content and browser assets to that pipeline. Retain the generated `_mdx/` files when deploying.

## Optional browser features

The [interactive sample](../samples/LithoSharp.MdxSample/content/02-interactive.mdx) shows a counter and tabs. [Selective hydration](../samples/LithoSharp.MdxSample/content/03-islands.mdx) illustrates load, idle, visibility, media-query and manual activation. Test each strategy at the deployed subpath.

## Trust, reproducibility and diagnosis

Review project modules and dependencies before running an MDX build. Keep the worker and its lock file together. If `LSMDX002` appears, check the worker directory, dependency restoration and Node.js executable. Run the browser checks again after changing component code or the dependency lock.

## Separate rendering from browser behavior

If static text renders but a control does nothing, check that the script files from the same build reached the host and loaded under the configured base path. Compare a static page and an interactive page in the [MDX sample](../samples/LithoSharp.MdxSample/README.md).

## Release the worker

During preview, the CLI keeps Node.js and esbuild running until the session ends. Edits to project components take effect on the next render. The browser reloads a page when its assets change or it contains interactive MDX islands.

When calling `MdxRenderer` directly from C#, declare `await using var renderer = new MdxRenderer(workerDirectory);` and keep it alive until the build finishes. A factory that returns a renderer to the CLI must leave it available after `ISiteFactory.CreateAsync` returns.
