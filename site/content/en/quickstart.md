---
title: Build your first documentation site
supported_version: "6.3"
---

Create a documentation site with one configuration file and a Markdown page.

## Prerequisites

To use the .NET tool, install the .NET 10 or 11 SDK. Start in a fresh working directory. The commands below target version 6.3.0. Check [NuGet](https://www.nuget.org/packages/LithoSharp.Tool) for availability.

## Install and create a site

```sh
dotnet tool install LithoSharp.Tool --version 6.3.0 --tool-path .tools
.tools/lithosharp init MyDocs
```

On Windows the executable is `.tools/lithosharp.exe`. The CLI creates `MyDocs/lithosharp.json` and `MyDocs/content/welcome.md`.

## Edit your first page

Replace the contents of `welcome.md` with this example.

```markdown
# Getting started

Welcome to my documentation site.

## First steps

Change this text and save the file.
```

The leading heading becomes the page title. The table of contents starts at “First steps”.

## Build and preview

```sh
.tools/lithosharp build MyDocs
.tools/lithosharp serve MyDocs --port 4317
```

Open [the preview](http://localhost:4317/welcome.html). Save another edit to see the change. Press Ctrl+C to stop the server.

## Prepare to publish

In `lithosharp.json`, set `site.title` and `site.baseUrl` to match your public site. Include the deployment path, for example `https://example.org/manual/`. Build again and publish the contents of `MyDocs/dist`.

## Next steps

Explore [typed content](typed-content.md), [the editor](tooling.md) or [deployment checks](operations.md).

## Check the files before uploading

Open `MyDocs/dist/llms.txt` and locate the Markdown link to your first article. After setting the public URL, run `.tools/lithosharp build MyDocs --dry-run` to validate edits. Run a normal build to refresh the files you will upload.
