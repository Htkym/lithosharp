# Known limitations

[日本語](known-limitations.ja.md)

Use these boundaries when deciding what to validate in a project or deployment.

## Markdown compatibility

LithoSharp pins Syntamark 4.1.0. The Docs renderer supports structured Markdown, including tables, lists, headings, directives and footnotes. Test syntax borrowed from another renderer. Raw HTML in ordinary Markdown is emitted as text. Use a registered component or trusted MDX for custom markup.

## Build cost and platform coverage

A .NET API project can require an SDK build and Roslyn diagnostics. Reusing those results depends on the project, its dependencies and the verified examples. A Markdown-only edit can skip that work. Budget for private page snapshots and stage data as well as your public files. See [build times and storage costs](performance.md).

## MDX and browser scope

MDX requires an explicitly restored worker and Node.js 24.13.0. The worker processes trusted code. A successful server render cannot prove that hydration, keyboard controls or static hosting work in every browser.

## Trust and publication

Review all files under `public/` and any generated assets. The default site publishes Markdown mirrors and indexes. Disable `agentReady` if the deployment should omit them. The output manifest contains file digests and paths. Store that manifest and build state outside the public tree.

To query published content without starting a project build, point [MCP](agent-ready.md) at `dist/`. Opening a project can run build targets, C# factories or MDX code. Use trusted projects only.

## Deployment and migration scope

LithoSharp generates static files. It does not render pages on the server for each request. A static host must preserve route paths, file types, directory indexes and the base path. Test `404.html` on the host. Conversion from other systems cannot reproduce arbitrary plugins or running applications. Verify links, anchors and images before switching traffic.

## Editor scope

Live diagnostics cover captured text and available project data. Changes in closed files, generated code or dynamic routes can require a refresh or a full build. A code action needs a precise, current source range. Check [editor support](language-server.md) and [diagnostics](diagnostics.md).

## Check limits before accepting an empty report

When the CLI reports `LSM013`, inspect the source size, included snippets and the reported parser limit. For [proofreading](proofreading.md), check `isComplete` and the parser status. A preview can still show the last successful build while the current edit is invalid.
