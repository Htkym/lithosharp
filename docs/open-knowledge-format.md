# Open Knowledge Format

[日本語](open-knowledge-format.ja.md)

LithoSharp reads local [OKF 0.2](https://github.com/GoogleCloudPlatform/open-knowledge-format/blob/ad30107c31c06aec8a7d5636e0d1058118604e6f/SPEC.md) and [OKF 0.3](https://github.com/open-knowledge-format/open-knowledge-format/blob/527e81aff55992be21507e97004286789126f88c/SPEC.md) bundles. A bundle can contain concepts, indexes, logs and auxiliary files. Inspection and preservation do not execute scripts or fetch referenced URLs.

## Inspect and validate

```sh
lithosharp okf inspect --input knowledge --format json --as-of 2026-11-13T00:00:00Z
lithosharp okf validate --input knowledge --strict-lint --format sarif
```

These operations read the selected directory directly. Supply an explicit offset for `--as-of` to make freshness checks reproducible. Use `--max-files`, `--max-discovery-entries`, `--max-file-bytes` and `--max-bundle-bytes` to bound discovery and reads. Check completeness and conformance separately. A structural failure always fails the check. `--strict-lint` also treats warnings as failures.

### Declare the bundle version

Create a root `index.md` and give `okf_version` a quoted string value.

```markdown
---
okf_version: "0.3"
---
# Knowledge

[Revenue](metrics/revenue.md)
```

A concept needs a nonempty string `type`. With 0.3, untyped Markdown is skipped as a concept, dot-prefixed paths are outside the bundle and `log.md` has no front matter. With 0.2, untyped concepts are invalid. Files named `index.md` or `log.md` are never concepts. Ordinary Markdown sites do not need this version declaration.

## Read metadata without changing it

Use `okf inspect --format json` to review metadata and diagnostics. In 0.3, relative metadata paths start at the document's directory. Paths beginning with a slash start at the bundle root. Date-only values mean midnight UTC. A datetime must include an offset.

In 0.3, verification records older than `generated.at` remain historical. Inspect current records, dates and sources independently. A label such as `HumanReviewed` describes declared metadata and cannot establish the actor's identity or prove the contents.

## Mount a bundle in a Docs site

Add `bundles` to `lithosharp.json`. This example publishes the index and selected notes from a sibling folder. The site can also have ordinary pages in `content/`. A site with only mounted pages needs no content directory.

```json
{
  "bundles": [
    {
      "path": "../knowledge",
      "routePrefix": "knowledge",
      "includePaths": ["index.md", "wiki/"]
    }
  ]
}
```

| Setting | Default | Effect |
| --- | --- | --- |
| `path` | Required | Directory relative to the project. Use a local folder inside the project or its parent. Symlinks and paths outside that boundary are rejected. |
| `routePrefix` | `"knowledge"` | Unique public route prefix for each mount |
| `includePaths` | `[]` | Allow all paths or select exact files and directory prefixes ending in `/` |
| `excludePaths` | `["raw/", "archive/"]` | Exclude matching files and directory trees even if included above |
| `excludeTypes` | `["raw-source"]` | Exclude notes by OKF type |
| `includeDrafts` | `false` | Include notes marked `draft` |
| `includeDeprecated` | `true` | Include deprecated notes and link to a published replacement from `superseded_by` |
| `includeLogs` | `false` | Publish change logs |
| `includeAuxiliary` | `false` | Copy selected non-Markdown files |

Specifying an array replaces its defaults. Review every change to the exclusions. Links to excluded files become non-clickable spans. Their labels and `data-okf-target` can still identify a private source. Keep sensitive names out of public text and link targets.

For `[^spec]`, give one source the ID `spec` in `sources[].id`. The ID must match the label exactly, including case. Blank or duplicate IDs cannot resolve a citation. An explicit footnote definition in the body takes precedence. Published files and HTTP(S) sources can become links. Other sources render as text. An unresolved citation still produces a diagnostic.

Set `sharpdeps.symbols` in the YAML header to associate a note with configured .NET or OpenAPI pages. The site reads both a nested mapping and a dotted key. See [Connect knowledge notes to a .NET API](knowledge-network.md) for a working configuration and release checks.

## Publish from C#

Use the overload with `OpenKnowledgePublishOptions` for the same defaults as a JSON mount. The older overload with `asOf` preserves its original behavior. It includes drafts by default and can publish logs, raw sources and auxiliary files.

```csharp
using LithoSharp;
using LithoSharp.Configuration;

public sealed class KnowledgeFactory : ISiteFactory
{
    public Task<DocsSite> CreateAsync(SiteFactoryContext context,
        CancellationToken cancellationToken = default) =>
        DocsSite.FromOpenKnowledgeAsync(
            Path.Combine(context.ProjectDirectory, "knowledge"),
            new SiteSettings { Title = "Knowledge", BaseUrl = "https://example.org/" },
            new OpenKnowledgePublishOptions { IncludePaths = ["index.md", "wiki/"] },
            cancellationToken);
}
```

## Preserve an existing bundle

```sh
lithosharp okf export --input knowledge --output exported-knowledge --format json
```

Use a new export directory. Export preserves captured bytes. Inspect the report and compare paths and hashes before using the copy.

## Create new OKF explicitly

Set `"okf": true` in `lithosharp.json` to generate a new 0.3 bundle of published reference articles under `knowledge/`. Reserve the generated paths. This operation creates a representation of published content. For exact preservation of an existing bundle, use `okf export`.

The root `knowledge/index.md` links to every concept using relative paths. Both URL styles keep `guide.md` as a concept. Reserved names such as `dir/index.md` and `log.md` map to `dir/overview.md` and `log-article.md` or a unique numbered variant. Run `lithosharp okf validate --input dist/knowledge --strict-lint` before publication.

Links between concepts use relative `.md` paths with `%20` for spaces and fragments for headings. API pages and HTML-only anchors retain public URLs. Descriptions and explicit `sharpdeps.symbols` travel with the article in its YAML header.

## Choose between an index and a bundle

To let a client read a single published page, use [Agent Ready](agent-ready.md). Choose OKF when the receiving tool needs a bundle with its own index and metadata. After export, run `lithosharp okf validate --input dist/knowledge --format json` from the project directory and inspect the report before distributing the bundle.
