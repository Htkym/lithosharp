---
title: "Installation"
date: "2026-01-03T09:00:00Z"
summary: "Install LithoSharp and create a documentation site."
tags:
  - guide
---

## Add the package

Run `dotnet add package LithoSharp --version 6.0.0` in a .NET 10 or 11 console project.
Put a Markdown file in `content/`. Its first heading can supply the page title.

## Generate the site

Create a `DocsSite` and call `await site.BuildAsync(projectDirectory)`.
The project directory contains the `content/` folder. Open `dist/index.html` through an HTTP server.
To preview edits in this sample, run `lithosharp serve LithoSharp.DocsSample.csproj`.

If you only need Markdown, install `LithoSharp.Tool` 6.0.0 and run `lithosharp init MyDocs` followed by `lithosharp build MyDocs`. The resulting project uses `lithosharp.json` instead of a factory.
