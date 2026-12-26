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

## Use the existing Docs pipeline

A C# factory can publish a local bundle through the common renderer. Set `includeDrafts` explicitly. Review auxiliary files before publication.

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
            asOf: DateTimeOffset.Parse("2026-11-13T00:00:00Z"),
            includeDrafts: false, cancellationToken: cancellationToken);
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

## Choose between an index and a bundle

To let a client read a single published page, use [Agent Ready](agent-ready.md). Choose OKF when the receiving tool needs a bundle with its own index and metadata. After export, run `lithosharp okf validate --input dist/knowledge --format json` from the project directory and inspect the report before distributing the bundle.
