---
title: "Getting started with the API"
date: "2026-01-05T09:00:00Z"
summary: "Generate a blog in a few lines using the LithoSharp API."
tags:
  - guide
  - lithosharp
sources:
  - type: github
    name: lithosharp/lithosharp
---

## The shape of the API

`BlogSampleFactory` returns a `DocsSite` with a `BlogSiteTemplate`.
The generator reads the Markdown files in `content/` and creates a page for each published entry.

## A minimal program

```csharp
using LithoSharp;

var blog = new DocsSite { Template = new BlogSiteTemplate() };
await blog.BuildAsync(Directory.GetCurrentDirectory());
```

## Inspect the output

Look for `index.html`, the post pages and `search-index.json` under `dist/`.
The default Agent Ready output includes `llms.txt` and the Markdown version of each post.

Use `llms-index.json` to find the Markdown URL of a post by title. Open the corresponding file under `dist/` to review the text a reader can retrieve.
