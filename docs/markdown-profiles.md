# Markdown and components

[日本語](markdown-profiles.ja.md)

The Docs renderer uses Syntamark 3.0.0. It supports structured headings, links, fenced code, lists, tables, footnotes, directives and admonitions. Choosing a front matter schema is separate from selecting a body renderer.

## Headings and links

A leading H1 can supply the page title. To choose a stable ID, use `## Install {#setup}`. A link such as `[Setup](setup.md#setup)` resolves from the source file. The builder rewrites the relative path and validates the destination and anchor.

## Components

A C# project can bind a named component to literal attributes. This is the directive used by the website.

```markdown
:::component name="version-badge" version="6.0"
:::
```

The website registers `DocsSite.Component`, checks the name and passes the attributes to a generated binder. It returns an `HtmlNode` containing the version. See [the model and renderer](../site/WebsiteModels.cs). Reject unknown components and invalid values.

For interactive React content use [MDX](mdx.md). For source ranges and analysis limitations see [Syntamark](syntamark-contracts.md).
