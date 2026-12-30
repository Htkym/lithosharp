# Quick Start

[日本語](quickstart.ja.md)

This walkthrough builds a small Markdown site, checks a source link and previews a heading change. All paths are relative to a new working directory. For existing sites, follow the upgrade steps for [6.2](migration-6.3.md), [6.1](migration-6.2.md), [6.0](migration-6.1.md) or [5.x](migration-6.0.md).

## Create a Markdown site

Choose the native CLI or install the .NET tool with the .NET 10 or 11 SDK. The commands below use a local tool. They target 6.3.0, so check [distribution and availability](distribution.md) before installation.

```sh
dotnet tool install LithoSharp.Tool --version 6.3.0 --tool-path .tools
.tools/lithosharp init MyDocs
```

On Windows, use `.tools/lithosharp.exe`. The starter contains `MyDocs/lithosharp.json` and `MyDocs/content/welcome.md`. Type checks from a C# model are optional.

## Link two Markdown pages

Set `site.title` in `MyDocs/lithosharp.json`. For local work keep `site.baseUrl` at `https://example.com/`. Replace `MyDocs/content/welcome.md` with this Markdown.

```markdown
# Welcome

Read [the setup steps](setup.md#install).

## First edit

Save the page to update the preview.
```

Create `MyDocs/content/setup.md`.

```markdown
# Setup

## Install

Install the CLI before creating the first project.
```

A C# project can also require metadata such as a title or publication date. See the [typed sample](../samples/LithoSharp.DocsSample/README.md).

## First build

```sh
.tools/lithosharp build MyDocs
```

Look for `MyDocs/dist/welcome.html`. It contains one page title, a table of contents starting at “First edit” and a link to `/setup.html#install`. Try changing the source link to `setup.md#missing`. The build reports the missing fragment and leaves the previously published files in place. Restore the original link.

After fixing the link, validate the edit without replacing `dist/`.

```sh
.tools/lithosharp build MyDocs --dry-run --format json
```

## Ask an assistant about the guide

Configure an [MCP client](agent-ready.md) to launch `.tools/lithosharp mcp MyDocs/dist` in your working directory. Ask “Which tool should I install before creating a project? Cite the Install section.” Check that the answer links to `setup.html#install`. A client with Skills over MCP can load `lithosharp-query` to follow search hits to the source text.

## Use generated references

With a [typed collection](typed-markdown-collections.md), generated C# references provide the routes assigned during compilation. Plain Markdown links keep the source filename. Both resolve to a public URL when the site is rendered.

## Build, check and preview

```sh
.tools/lithosharp serve MyDocs --port 4317
```

Open [the welcome page](http://localhost:4317/welcome.html). Change a paragraph and save. Stop the server with Ctrl+C. Preview uses in-memory output, so build again before deployment.

## CI for this Docs project

For a candidate you want to publish, generate and validate in one step.

```sh
.tools/lithosharp build MyDocs --emit-deploy-manifest deploy.json
```

For a validation-only job use `build MyDocs --dry-run`. Keep the manifest and build state outside the deployment root.

## Add MDX and an interactive component

Regular Markdown needs no Node.js. Interactive pages require the [optional MDX worker](mdx.md). Review dependencies and restore them explicitly before rendering a trusted MDX source.

## Production output

Set `site.baseUrl` to the exact public URL including the deployment path. For example, a site at `https://example.org/manual/` needs `/manual/` in that URL. Rebuild and publish the contents of `MyDocs/dist/`. Use [verify-dist](generated-output-checks.md) to inspect an existing copy after transfer.

## Examples and next steps

- [Use a shared C# factory](cli.md)
- [Customize the Docs template](docs-template.md)
- [Set up VS Code](../extensions/lithosharp-vscode/README.md)
- [Review the output contracts](compatibility-contract.md)
