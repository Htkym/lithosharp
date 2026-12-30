---
title: Upgrade to LithoSharp 6.3
supported_version: "6.3"
---

Upgrade the CLI and the packages a site uses together. Use a new output directory until you have compared the published URLs and anchors with the previous release.

## Upgrade from 6.2

Follow the [6.3 upgrade guide](/reference/en/migration-6.3/) to check the .NET 10 tool, OpenAPI 3.1 output and regenerated caches. Keep your existing `lithosharp.json`.

## Upgrade from 6.1

Follow the [6.2 upgrade guide](/reference/en/migration-6.2/) to update your packages. Before mounting an existing OKF bundle, [review which notes to publish](knowledge.md).

## Upgrade from 6.0

Keep your existing configuration and run `lithosharp build --verify-hashes`. Check the changes to the [build cache, published assets and OKF paths](/reference/en/migration-6.1/) before deploying.

## Upgrade from 5.x

| Previous setup | Change for 6.0 |
|---|---|
| Project template | Run `lithosharp init` for a Markdown project |
| Separate generator, analyzer, code fix or image packages | Reference `LithoSharp` |
| `SiteDefinition` or `DocumentationSite` | Return `DocsSite` from `ISiteFactory.CreateAsync` |
| Published links under `/posts/` | Set `routePrefix` to `"posts"` if those addresses must remain stable |
| Build followed by a second generation for validation | Run `lithosharp build` once |

Review the first heading of each article. A leading H1 supplies a missing title and keeps its anchor. Set `stripLeadingH1` to `false` if a different leading H1 belongs in the article body.

## Upgrade from 4.x

Check the [5.0 migration notes](/reference/en/migration-5.0/) for SDK and renderer changes. Version 6.3 uses [Syntamark 4.1.0](/reference/en/syntamark-contracts/). Review generated heading IDs and footnote links after the upgrade.

## Upgrade from 3.x

Add the explicit version to any OKF bundle before it is validated. See [knowledge](knowledge.md).

## Upgrade from 2.x or earlier

Review [the earlier migration guide](/reference/en/migration-3.0/) before converting a collection. Check old YAML field names and public routes.

## Replace v5 validation commands

Use `lithosharp build --dry-run` for source validation and `lithosharp verify-dist -o dist --base-url https://example.org/manual/` for an existing output tree. Supply the site's real public URL. The [migration checklist](/reference/en/migration-6.0/) covers packages, factory signatures and editor profiles.
