---
title: Features
supported_version: "6.3"
---

Start with [a Markdown site](quickstart.md). Choose the tools below as your site grows.

## Write Markdown with a C# content contract

Use `StaticContentCollection` to describe article metadata. The generated binder checks required fields and converts YAML values to the types on your model. This site's [working example](/examples/en/typed-content/) publishes two translations from one collection.

## Organize documentation for your readers

Group related files in directories. Write links using the source filename and heading, for example `[First page](quickstart.md#edit-your-first-page)`. The target remains a readable [link in Markdown](quickstart.md#edit-your-first-page).

## Validate and publish a knowledge bundle

[Inspect a local bundle](knowledge.md) to review the declared version and sources. Open the [example bundle](/knowledge/index.html) to compare the two language variants.

## Components in Markdown

The [version badge](profiles.md) is a registered component. It binds an attribute to a C# property and returns an HTML node. For interactive React content, see [MDX](extended.md).

## Publish API reference alongside your guides

Set `api.projects` for .NET projects or `api.openapi` for OpenAPI 3.0 / 3.1 JSON. Use `api-diff` to find articles affected by a signature change. [Browse the package catalogs](api.md) for declarations and parameter names.

## Verify the published files

`build` validates internal targets before replacing the existing output. Use `--emit-deploy-manifest` to record paths and checksums for delivery. See [operations](operations.md).

## Extend your site

A C# factory returns one `DocsSite` for the build. It can supply [typed pages](typed-content.md), [navigation](documentation.md) and [assets](images.md).

## What does an AI assistant read?

Run `lithosharp mcp MyDocs/dist` from your MCP client to search a local build. The [`lithosharp-query` skill](/reference/en/agent-ready/) guides the assistant from a search result to the original section and its URL. It also shows how to select one API overload.

The default build generates Markdown articles and a [machine-readable index](/reference/en/agent-ready-metadata/). A client can select a heading or .NET symbol before downloading a page. Use [Open Knowledge Format](knowledge.md) to exchange a separate bundle with source metadata.
