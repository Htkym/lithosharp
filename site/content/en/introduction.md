---
title: Introduction
supported_version: "6.3"
---

LithoSharp publishes documentation as static HTML. Write your first guide in Markdown and configure its title, language and public URL in `lithosharp.json`. You can add a C# project when the site needs several collections or custom navigation.

## Start here

[Build your first site](quickstart.md) or [upgrade an existing site](migration.md). The Markdown workflow uses the local CLI and needs no Node.js or React.

## What you can build

- [Documentation](documentation.md) with navigation, a table of contents and local search.
- [Typed collections](typed-content.md) with generated references and front matter checks.
- [.NET and OpenAPI references](api.md) alongside the guides that use the API.
- [MCP and Skills over MCP](tooling.md) for assistants that search your site and cite individual sections.
- [Connect design notes to .NET APIs](/reference/en/knowledge-network/) to find notes affected by a change. Choose what to publish from your [OKF bundle](knowledge.md).
- [MDX pages](extended.md) with interactive React components.

## From content to published pages

Use source-relative links such as `[Setup](quickstart.md)`. The build maps them to public routes, checks fragment targets and publishes the validated files. See the [feature guide](features.md) and [deployment workflow](operations.md).

## LithoSharp 6 at a glance

The CLI reads Markdown from `content/` and publishes the result in `dist/`. Read [the CLI reference](/reference/en/cli/) for build options or [the package guide](/reference/en/distribution/) for .NET 10 and 11 projects.
