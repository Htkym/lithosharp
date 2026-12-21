---
title: "Configuration"
date: "2026-01-04T09:00:00Z"
summary: "Configure site metadata and documentation navigation."
tags:
  - guide
---

## Site settings

Set the title, description, base URL, language and time zone in `DocsSite.Site`.
With the CLI, the same settings live under `site` in `lithosharp.json`.

## Navigation

Use `Template.CollapseTopics` to group links under expandable headings.
For a custom sidebar, return an `HtmlNode` from `DocsSite.Navigation`.
The callback receives the page URL, language and published entries.

To check the deployment path, compare a link in the menu with the Markdown URL in `dist/llms-index.json`. Both should include the path from your base URL.
