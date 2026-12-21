# Agent Ready metadata and discovery

[日本語](agent-ready-metadata.ja.md)

The generated discovery files describe published articles under the configured public URL. Their URLs include the deployment path.

## Enable metadata explicitly

Set `site.baseUrl` before generating a public build. The `agentReady` setting enables [article mirrors](agent-ready.md) and the discovery files by default. Turn it off explicitly when these files should be excluded.

## Discovery and llms.txt

`llms.txt` contains the site title and a list of links to Markdown files. `llms-full.txt` combines article text. A consumer that only needs selected articles can load `llms-index.json` and request individual files.

## Structured data policies

The JSON index is an array with one entry per published article.

| Field | Meaning |
|---|---|
| `url` | Absolute Markdown URL |
| `bytes` | UTF-8 byte count |
| `estimatedTokens` | Approximation based on bytes, rounded up at three bytes per token |
| `headings` | Section level, ID and text |
| `symbols` | Explicit and resolved API identifiers |

A token estimate is only a planning aid. Measure the selected tokenizer and the exact content before enforcing a model limit.

## Custom layouts

The index follows structured article nodes. Navigation and site-wide footer text belong to the page layout. Test any component that exposes content essential to understanding a guide.

## robots.txt and sitemap

`sitemap.xml` lists published page URLs. A separate `robots.txt` can be placed in `public/`. Review crawler policy and access controls independently. A public index should contain only public information.

## What is verified

The website checks that mirror files exist, their byte counts match, and indexed section IDs occur in the HTML. Inspect deployed headers and streaming behavior on the target host.
