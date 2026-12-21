# Publish Agent Ready Markdown

[日本語](agent-ready.ja.md)

The default site publishes a Markdown version of each article, a text directory and a JSON index. Use these files to offer a simple reading path for tools. Check what the mirrors contain before deploying.

## Enable the feature

The root setting `agentReady` defaults to `true`. Set `"agentReady": false` to omit the mirrors, `llms.txt`, `llms-full.txt` and `llms-index.json`. In a C# site use `DocsSite.AgentReady`. The separate `okf` setting controls [knowledge export](open-knowledge-format.md).

## Select Markdown provision and index listing

Only published articles enter the mirror set. A draft excluded from article generation has no corresponding public article. A file placed directly under `public/` is a separate public input. Keep private source material outside that directory.

## Routes, source text, and public metadata

| Article output | Markdown output |
|---|---|
| `manual/setup.html` | `manual/setup.md` |
| `manual/setup/index.html` | `manual/setup/index.md` |

The renderer collects article content while emitting HTML. The Markdown is a reading representation. It does not reproduce every source character, front matter field or browser behavior. See [the metadata format](agent-ready-metadata.md).

## Typed renderers and complete providers

A C# factory controls which `GuideSource` values it returns. Check the publication policy before computing aggregate pages, menus or summaries. Values made visible by a component can appear in a mirror too.

## Static MDX and explicit providers

An MDX worker can return structured article content. Inspect the resulting text for interactive examples, code and any information you intended to keep private. Keep secrets out of page props.

## Inspect provision outcomes

After `lithosharp build`, inspect `dist/llms.txt`. Follow several entries under the public base path. Compare the Markdown heading text and links with the corresponding HTML article.

## Cache reuse and declared dependencies

A verified unchanged build can reuse its indexed output. Changing a route or title can affect discovery and links in other documents. Keep the full output set together.

## Partial builds, removal, and disabling

When a page becomes private, rebuild and verify that the public artifact, mirror and index entry are absent. Delete stale copies from the deployment and any independent HTTP cache.

## Quality and serving checks

Use [existing output inspection](generated-output-checks.md) after transferring files. Check the host's status codes, content types and response bodies. A missing Markdown file must not be served as the HTML home page.

## Choose a file for an AI client

Use `llms.txt` for a list of titles and links. To answer a question about one heading or API symbol, [query the JSON index](agent-ready-metadata.md) and fetch just the matching Markdown file. For an offline corpus, download `llms-full.txt` and keep the build version alongside it.
