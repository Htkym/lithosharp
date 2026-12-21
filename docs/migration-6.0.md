# Upgrade to LithoSharp 6.0

[日本語](migration-6.0.ja.md)

Before upgrading, keep a copy of the last published output, its base URL and your project. Use a fresh destination for the first v6 build. If your deployment depends on existing addresses, record the routes and anchors you must retain.

## Choose a project

A Markdown site can use `lithosharp.json` plus `content/` and `public/`. Run `lithosharp init MyDocs` in a new location to obtain a working configuration, then copy your manuscripts into it. Use a C# project when the build creates pages from several sources or needs custom navigation.

| 5.x | 6.0 |
|---|---|
| `LithoSharp.ProjectTemplates` and `lithosharp new` | `lithosharp init` |
| Separate generator, analyzer, code fix and image packages | `LithoSharp` includes these features |
| `SiteDefinition`, `MarkdownPost`, `DocumentationSite` and `MdxBlogSite` | `DocsSite` and `GuideSource` |
| Markdown-only site using the MDX package for its layout | The built-in Docs template |
| Two builds for generation and checks | `lithosharp build` validates its staged files |
| `check`, `check-output` | `build --dry-run`, `verify-dist` |
| Standalone editor server | `lithosharp lsp` from the matching CLI |

For a C# project, implement `Task<DocsSite> CreateAsync(SiteFactoryContext context, CancellationToken cancellationToken)` on `ISiteFactory`. See the [factory example](cli.md) and [typed input guide](typed-markdown-collections.md).

## Preserve published addresses

By default, `content/basics/setup.md` becomes `basics/setup.html`. Set `routePrefix` to `"posts"` to preserve an existing `/posts/` hierarchy, or set `urlStyle` to `"clean"` to generate directory indexes. Give exceptional pages an explicit route.

Write relative links using the source paths. Confirm any renamed heading with a link test. A leading H1 supplies a missing title. To retain a different first heading in the body, set `stripLeadingH1` to `false`. Use `{#custom-id}` or `GuideSource.AnchorAliases` for old fragments.

## Check delivery

```sh
lithosharp build MyDocs --output candidate --emit-deploy-manifest candidate.json
lithosharp verify-dist --output candidate --base-url https://example.org/manual/
```

Use your configured URL, including any subdirectory. Compare [the candidate with your baseline](generated-output-checks.md), inspect language links and search, and confirm what is exposed by [the Markdown mirrors](agent-ready.md). Publish the files listed in the deployment manifest. Keep `.lithosharp/` private.

## Update Markdown inputs

LithoSharp 6 uses [Syntamark 4.0.1](syntamark-contracts.md) and the `syntamark/4` documentation profile. If you specify a Markdown profile in an editor manifest or proofreading command, select `syntamark/4` or `commonmark/0.31.2`. Regenerate old manifests. Remove any source-package import from the compiler project and restore its dependencies.

Check links to repeated headings, punctuation and Japanese text. Use `{#setup}` for a stable public anchor. Separate reference definitions from the preceding paragraph with a blank line. Check the original label when a footnote reports `LMD030` or `LMD031`.

Use the [distribution guide](distribution.md) for native and .NET installation options.

## Finish the upgrade in CI

Pin the CLI and each retained package to 6.0.0. Run `lithosharp capabilities --format json` on the runner, restore the project and review the lockfile changes. Rebuild the site from clean state. Compare a nested URL, an old heading link, a search result and a Markdown mirror before publishing `dist/`. Keep the previous deployment available for rollback.
