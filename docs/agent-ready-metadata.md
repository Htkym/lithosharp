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
| `title` | Article title |
| `url` | Absolute Markdown URL |
| `sourcePath` | Logical source or generated API page path |
| `mirror` | Markdown path relative to the output directory |
| `publicUrl` | Absolute public HTML URL |
| `apiSymbols` | API definitions mapped to anchors. An empty anchor points to the top of the page |
| `apiParameters` | Parameter names keyed by C# signature anchor |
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

## Retrieve one article by heading

With the [quick start](quickstart.md) site built, run this Python 3 example from the directory containing `MyDocs`. It prints the Markdown URL and size of the page containing the Install section.

```python
import json
from pathlib import Path

pages = json.loads(Path("MyDocs/dist/llms-index.json").read_bytes())
for page in pages:
    if any(h["id"] == "install" for h in page["headings"]):
        print(page["title"], page["url"], page["bytes"])
```

For the [OpenAPI example](cli.md#publish-an-openapi-reference), look for `O:POST webhook:orderCreated` or `S:Order` in `apiSymbols`. This map identifies the page that defines the API. A guide can mention the same ID in `symbols`. Pass the ID to [`get_api_symbol`](agent-ready.md) to retrieve the definition and related guides.

For a .NET reference, look for a documentation identifier in `symbols`. This list can be empty, particularly for custom reference pages. In that case, match the API name against `title` or `headings`. Fetch the selected `url` after deployment. The heading ID identifies the matching section in the HTML page.
