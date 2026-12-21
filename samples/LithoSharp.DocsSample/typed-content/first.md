---
title: "Typed collections in practice"
summary: "A typed Markdown article used by the Docs sample."
published_from: "2026-08-01T00:00:00Z"
tags:
  - collections
  - docs
environments:
  - Production
---

# Typed collections in practice

## Typed rendering

The v6 factory loads the article through `MarkdownContentCollectionLoader`. Its generated binder reads the title and publication fields. The component below uses a second binder for the version and stability attributes.

:::component name="version-badge" version="6.0" stability="Preview"
:::
