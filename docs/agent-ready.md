# Publish Agent Ready Markdown

[日本語](agent-ready.ja.md)

To let an assistant search a local build, use [MCP and Skills over MCP](#query-a-local-site-over-mcp). For an HTTP client, the default site publishes a Markdown version of each article, a text directory and a JSON index. Check what the mirrors contain before deploying.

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

## Query a local site over MCP

Once you have [built a site](quickstart.md), set your MCP client's transport to `stdio`. Set the command to the path of your CLI and supply `mcp` and the absolute path of `MyDocs/dist` as two arguments. The equivalent command from the working directory is `.tools/lithosharp mcp MyDocs/dist`. The process waits for requests on standard input. No preview server is required.

Keep `llms-index.json`, `search-index.json`, Markdown mirrors and any `search/` chunks together. The native CLI reads them locally without an SDK. Rebuild and restart the server to pick up a new snapshot. Check your client's data policy before sharing private documents with a model.

| Tool | Example arguments | What to use |
| --- | --- | --- |
| `search_docs` | `{"query":"Install","limit":3}` | Ranked sections with the original source path, excerpt and URL. Retain the URL including its fragment for the citation. |
| `get_section` | `{"pathOrUrl":"setup.md","anchor":"install"}` | The matching section from the quick start. You can also pass a search result URL as `pathOrUrl`. Omit the fragment and anchor for the introduction and heading IDs. |
| `get_api_symbol` | `{"symbol":"O:GET /items"}` | A declaration, its parameters and related guides, if your site documents this operation. A .NET ID such as `M:Store.Cart.Clear` also works. |

Search returns up to eight hits by default. Set `limit` between 1 and 20. For search and section requests, `maxTokens` can lower the server's `--max-tokens` budget (default 4,000). The server estimates tokens from UTF-8 byte counts. If a passage ends early, request a smaller section or increase the budget.

For a trusted project, `lithosharp mcp MyDocs --allow-compile` also offers `verify_csharp_snippet` when the compiler is installed. For example, `{"code":"int n = 42;"}` asks for compiler diagnostics without running the snippet. A built directory never offers this tool. Opening a project can run build targets, factories or MDX code even when snippet verification is disabled.

### Query a site with Skills over MCP

A client that supports [Skills over MCP](https://modelcontextprotocol.io/extensions/skills/overview) discovers `skill://lithosharp-query/SKILL.md` with `skills/list` or `skills/get`. The server only serves the embedded instructions and API examples through `resources/read`. Files in a project cannot replace them. Review the server identity and skill before approving it in your client.

For example, to answer “How do I create a layout?” from a Japanese guide, call `search_docs` with `レイアウト作成` and pass the matching URL, including its anchor, to `get_section`. To inspect an overload, pass the complete documentation ID to `get_api_symbol`.

In Copilot CLI 1.0.129, start the client with `MCP_SKILLS=true`, connect the server and run `/skills list`. For a server named `litho`, look for `mcp:litho:lithosharp-query`. Review the request to load the skill and choose **Allow once** if appropriate.

Clients without this extension can use the MCP tools directly. For clients that load local skills, copy the entire `skills/lithosharp-query` folder from the native ZIP into the client's skills directory.
