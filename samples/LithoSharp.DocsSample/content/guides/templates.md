---
title: "Templates"
date: "2026-01-05T09:00:00Z"
summary: "Choose the built-in layout or implement a custom template."
tags:
  - guide
  - templates
---

## Built-in templates

`DocsSiteTemplate` is the default. Set `Template = new BlogSiteTemplate()`
on the same `DocsSite` to use a blog listing.

## Customize a page

The `Component` callback returns an `HtmlNode` for a named directive and its attributes.
See the example in `MarkdownComponents.cs`. To add a stylesheet, include its relative
path in `Theme.CssFiles` and place it under `public/`.
