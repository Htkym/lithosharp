---
title: Open Knowledge Format
supported_version: "6.2"
---

An Open Knowledge Format (OKF) bundle stores concepts, sources and metadata in Markdown. You can validate a local bundle before publishing its contents.

## Choose the bundle version

Declare `okf_version: "0.2"` or `okf_version: "0.3"` in the YAML header of the bundle's root `index.md`. Version 0.3 resolves a relative source path from the document that contains it. A path starting with a slash refers to the bundle root.

## Inspect a local bundle

```sh
lithosharp okf inspect --input knowledge --format json
lithosharp okf validate --input knowledge --format sarif
```

Validation checks structure and references. Review the evidence behind any claims separately.

## Render a bundle in Docs

To publish notes beside the API reference, add this configuration to `docs/lithosharp.json`.

```json
{
  "bundles": [
    { "path": "../knowledge", "includePaths": ["index.md", "wiki/"] }
  ],
  "api": { "projects": ["../src/Shop/Shop.csproj"] }
}
```

Follow [Connect knowledge notes to a .NET API](/reference/en/knowledge-network/) to create a sample, check references with SharpDeps and configure three MCP servers. Review the [filters for drafts and private sources](/reference/en/open-knowledge-format/) before publishing.

The [sample bundle](/knowledge/index.html) is a pair of Markdown articles in this site. Its source documents use version 0.2. The site factory assigns each article a `GuideSource` with its own language and route.

To export your published articles as a bundle, enable `okf` in your site configuration. Reserve `knowledge/` for the generated files. For the ordinary Markdown mirrors, see [the indexing guide](/reference/en/agent-ready/).

## Find one article without downloading the bundle

Use `llms-index.json` for individual page URLs, headings and estimated token counts. The [retrieval example](/reference/en/agent-ready-metadata/) selects a Markdown file by heading. The OKF bundle has its own `index.md` and version.
