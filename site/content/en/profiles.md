---
title: Choose a Markdown profile and render components
supported_version: "6.3"
---

The documentation renderer uses Syntamark 4.1.0 to turn Markdown into structured nodes. It reads headings, links, tables, code, footnotes and component directives. A leading H1 can provide the document title.[^title]

## Render a version badge

This page contains the directive below. The badge following it shows the actual output.

```markdown
:::component name="version-badge" version="6.3"
:::
```

:::component name="version-badge" version="6.3"
:::

`WebsiteComponents.Render` looks up the registered name and passes its attributes to `GeneratedBadges.Binder`. The binder checks the required `Version` property. An unknown name or invalid value stops generation. The component returns an `HtmlNode` that encodes the text value.

## Keep a link stable after a rename

Publish `## Install {#setup}` and link to `#setup`. If the visible heading changes to “Install the CLI”, keep the same ID. Check [how Syntamark 4 resolves headings](/reference/en/syntamark-contracts/) before migrating duplicate titles.

[^title]: The heading is omitted from the body and table of contents when `stripLeadingH1` is enabled.
