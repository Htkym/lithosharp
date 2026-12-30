# Changelog

[日本語](CHANGELOG.ja.md)

## 6.3.0

- Use the bundled compiler and card generator with a .NET 10-only installation. The source generator reuses validated Markdown across unrelated C# edits.
- Publish OpenAPI 3.1 webhooks, named examples and links between schemas. MCP `get_api_symbol` includes request bodies, responses and schema properties.
- Reuse parsed guides in `api-diff`. Syntamark 4.1.0 resolves OKF citations and maps fenced code to source spans. Page caches now use compressed packs. See the [6.2 upgrade guide](docs/migration-6.3.md).

## 6.2.0

- Mount selected OKF notes with `bundles`. Raw inputs, archives, drafts, logs and auxiliary files stay private by default.
- Resolve citations against `sources[].id` and render custom alert titles with Syntamark 4.0.2.
- Connect notes to API pages with `sharpdeps.symbols`. Find related guides through MCP and `api-diff`. OKF exports preserve relative links and symbols. See the [walkthrough](docs/knowledge-network.md).

## 6.1.0

- Use `lithosharp mcp` to search a built site or local project, retrieve sections and inspect API declarations. The server includes `lithosharp-query` for Skills over MCP. VS Code extension 0.8.0 registers the server in trusted workspaces.
- Publish OpenAPI 3 operations and schemas with `api.openapi`. Use `api-diff` to locate guides and examples affected by .NET or OpenAPI changes.
- Check bilingual revisions and structure with `translation`. Limit proofreading to changed files with `proofread --git-diff`. Run trusted examples by explicitly invoking `test-examples`.
- Configure navigation with `sidebar` and `locales`. Large sites include the current group and adjacent links in HTML. The build highlights code and selected lines. Setting `"okf": true` generates OKF 0.3.
- Reuse article, search, API, MDX and social card results across builds. Use `--verify-hashes` to check file contents and `--no-build` to use existing assemblies.
- Preview reuses MDX and C# workers. Pages with unchanged assets and no interactive MDX islands retain the scroll position and search query on refresh. The language server prioritizes open documents and indexes the rest in parallel.

## 6.0.0

This major release uses four NuGet packages and the CLI from the same release for editor support. Start with [installation](docs/distribution.md) and the [v5 to v6 migration table](docs/migration-6.0.md). The VS Code extension targets 0.7.0.

- Preserve the last valid preview when Markdown analysis stops with `LSM013`. Reconcile generated routes when a file changes during startup or a rebuild.
- Keep older heading links through aliases and use the same heading IDs for the page, table of contents and Markdown index.
- Start a Markdown guide with `lithosharp init`. The native CLI handles builds, previews and language service requests. A trusted C# factory can supply the same `DocsSite` model.
- `build` stages and checks the output. Use `--dry-run` for validation and `verify-dist` to audit existing files. State and optional deployment manifests stay outside the public directory.
- Page titles preserve the leading H1 anchor. Relative Markdown links resolve to published URLs, with source locations for missing targets. Navigation, section search and Markdown mirrors share the rendered content.
- Generate API pages from projects or solutions, connect guides with `sharpdeps.symbols` and compile `csharp verify` examples. Agent Ready adds a full Markdown export and per-page estimates. Social cards use SVG by default.
- The editor sends incremental changes. Proofreading can report exact source ranges, preview replacements and write SARIF.
- Source generators, analyzers, code fixes and image support ship with `LithoSharp`. Choose `LithoSharp.Tool`, `LithoSharp.Mdx` and `LithoSharp.Testing` as needed.
- Use Syntamark 4.0.1 across site builds, compiler extensions, editor diagnostics and proofreading. The default profile is `syntamark/4`. Check [heading IDs and footnotes](docs/syntamark-contracts.md) during migration.

## 5.0.0

This is the release target for all nine LithoSharp NuGet packages. The VS Code extension targets 0.6.0 on its own release schedule. Check [NuGet](https://www.nuget.org/packages/LithoSharp) and the [VS Code Marketplace](https://marketplace.visualstudio.com/items?itemName=htkym.lithosharp) for availability. See the [5.0 migration guide](docs/migration-5.0.md) for upgrade steps and runtime compatibility.

- Ship Core, Mdx, Images, Testing and Tool assets for both `net10.0` and `net11.0`. The `Framework` parameter defaults to `net10.0` in all four templates. Choose .NET 11 with `--framework net11.0`.
- Adopt the official Syntamark 3.0.0 runtime/Source pair. The runtime includes assemblies for both targets and retains `InternalsVisibleTo` access for LithoSharp on .NET 11. Projects that compile `Syntamark.Source` directly now require C# 14 or later.
- Bundle the `net10.0` language server with `RollForward=Major` in VS Code extension 0.6.0. It can run on machines with .NET 10, .NET 11, or both.
- Use .NET 11 process APIs on the `net11.0` path to restrict handle inheritance and tie the MDX worker and site host to their parent on Windows and Linux. Exit handling bounds stdout and stderr draining, so trailing diagnostics can be truncated.
- Use `System.Threading.Lock`, `GeneratedRegex` and selected C# 14 and C# 15 features internally. Keep the public API compatible with 4.0.0, with no public `union` or `closed` types. The PNG codec uses `ZLibEncoder` and `ZLibDecoder` on .NET 11 and `ZLibStream` on .NET 10.
- Escape generated identifiers such as `union`, `closed` and `with` with `@`, and exercise the generators, analyzers and code fixes with C# 14 and 15 consumers. Compiler components retain `netstandard2.0` and Roslyn 4.14.0 for .NET 10 SDK compatibility.
- Stabilize MDX browser bundle paths across targets and track package resolution inputs when reusing bundles. The repository website now targets `net11.0`, while samples retain `net10.0`.
- Record watch queue overflow atomically with barrier admission and shutdown. Drain admitted changes and report pending loss on graceful stop. Check the ordering with the bounded TLA+ model and TLC 1.7.4 in CI. See [formal verification](docs/formal-verification.md).
- Test both framework targets and check the installed tool and extension in CI, with a separate SDK 10-only job that builds a net10.0 site from the packed Docs template. Require Linux release verification before NuGet publication.

## 4.0.0

- **Migration:** LithoSharp requires a quoted `okf_version: "0.2"` or `okf_version: "0.3"` in the OKF bundle’s root `index.md` for validation and site generation. Declare `"0.2"` to retain the existing rules. Ordinary Markdown is unaffected.
- OKF 0.3 derives trust from current verification only and interprets date-only metadata as midnight UTC. Metadata paths without a leading slash resolve relative to the containing document, with no fallback to the bundle root.
- Byte-preserving export still copies a complete captured bundle even when validation fails. LithoSharp does not execute computations or perform runtime attestation. For 0.3 validation, use `lithosharp okf validate`; live editor diagnostics and reference editing do not apply the 0.3 rules.

## 3.1.0

- Highlight the current heading in Docs and MDX tables of contents while retaining ordinary anchor links without JavaScript.

- Add `DocsSiteTemplate.NavigationRenderer` for a shared sidebar across collections and utility pages. Header search shows matching titles and excerpts below the input.
- Group API reference navigation by namespace and type, with member pages and breadcrumbs for moving back through the hierarchy.
- Restore the saved MDX theme before the first render and retain shared stylesheets during enhanced navigation to reduce visual flashes.

- Add `PageLayoutContent.DocumentationChrome` and `DocumentationPageChrome` so custom layouts can arrange the article, breadcrumbs, search, language/version links, headings and adjacent-page navigation separately. Existing `Body` content remains available.
- Add `DocumentationSearchScope.Site` for searching the shared site index in the current language, including language-neutral pages. The default collection scope remains unchanged. Improve search-result snippets and language filtering.
- Improve responsive Docs navigation and typography, place the table of contents before the article on narrower screens, and omit empty tables of contents. API language links use existing translated counterparts.
- Add code-block copying to the shared Core and MDX browser support, with a manual-copy fallback when clipboard access is unavailable.
- Update the Docs and MDX project templates and refresh the bilingual documentation site with site-wide search, collapsible categories, language navigation and practical getting-started examples.

## 3.0.0

- Adopt the fixed Syntamark 2.0.0 runtime/Source pair. Keep `lithosharp-markdown/1` as the default; explicitly select `syntamark-docs/2` for native footnotes and registered typed components. Full CommonMark/GFM conformance is not claimed.
- Remove YamlDotNet and SkiaSharp dependencies. Replace YAML attributes with `ContentName` and `ContentIgnore`, and use the strict native YAML subset. Core uses existing images and declared dimensions; optional `LithoSharp.Images` provides limited PNG processing, without font/text drawing or JPEG/WebP/AVIF encoding. See the [breaking changes and migration steps](docs/migration-3.0.md).
- Connect acquired C# schemas, document semantic constraints and scoped reference navigation to editing. Guard Markdown rename previews and edits with current source evidence; incomplete catalogs, dynamic references and C# callers remain separate review scopes. Typing does not execute site code.
- Add publication-baseline URL/anchor comparison, source mapping, explicit trusted snippet verification and revision-bound translation reviews. Builds do not advance publication baselines or translation approvals.
- Add local [OKF v0.2 bundle inspection, validation, Docs rendering and preserved export](docs/open-knowledge-format.md). Unknown metadata and original bytes are retained; unsupported syntax is not validated conformance, and declared verification records do not prove content truth.
- Add opt-in [Agent Ready Markdown](docs/agent-ready.md), discovery links, JSON-LD and robots policies. HTML remains canonical. Unsupported automatic conversion is omitted with a diagnostic; Required Markdown stops publication when a complete counterpart is unavailable. These features do not guarantee external-agent use or search visibility.
- Narrow supported MDX rebuild work and reuse verified Markdown/cache data while retaining validation. Performance depends on content and cache state. Browser delivery checks cover selected fixtures; production-host behavior and broader compatibility require separate verification. See [known limitations](docs/known-limitations.md).
- Target NuGet components and the language server at 3.0.0, with the independently versioned VS Code extension at 0.5.0.

## 2.2.0

- Connect typed content collections to the existing Docs shell, scoped navigation, topic cards, table of contents and previous/next links with `RenderDocs`. Reuse compiled Markdown analysis and retain source identities through the build graph.
- Make the Docs template and sample use generated catalogs, binders and references. The template includes two pages, preserves structured diagnostics, and explicitly fails on generated-output quality errors without external HTTP checks.
- Separate editor document analysis, project context, schema coverage and explicit build/check results. Validate CLI JSON before adopting its result and discard stale project/input generations.
- Add linked English/Japanese diagnostic guidance, adoption and migration guides, and performance reference times. Results describe their workload and do not imply universal speedups.
- Align the NuGet components at 2.2.0 and the independently versioned extension at 0.4.0. Syntamark remains at the verified 1.2.0 runtime/Source pair. Check each distribution channel for availability.

## 2.1.3

- Adopt the verified published Syntamark 1.2.0 runtime/Source pair while retaining the default `lithosharp-markdown/1` profile and existing public APIs.
- Give unavailable Markdown analysis its own `LSM013` diagnostic, retaining `LSM011` for missing code-inclusion files and `LSM012` for missing regions.
- Include parser identity and the loaded runtime module in persistent Markdown cache identity, so upgrades cannot reuse incompatible parsed output.
- Use header-only compiler scanning and shared body analysis. Keep original/transformed diagnostic locations separate, replay verified collection warnings, and stop generation before publication when required analysis is unavailable.
- Add a typed Docs walkthrough connecting C# schemas, generated references, editing, generation and output checks, with isolated invalid/unproven examples. Complete the English/Japanese guides and current package instructions.
- Add task-oriented English/Japanese documentation indexes, repair NuGet README links and preserve the upstream Syntamark notice in redistributed compiler, CLI and language-server payloads.
- VS Code section outlines and unavailable-analysis reporting ship separately in extension 0.3.0. No site-generation speedup or full CommonMark conformance is claimed.

## 2.1.2

- Reuse Docs settings and header-search text serialization within each generation instead of repeating it for HTML nodes.
- Reduce repeated content-owner lookups and Docs previous/next-page position scans.
- Avoid an extra byte-array copy when reading verified rendered-body cache entries. Full hash validation and strict UTF-8 decoding remain enabled.
- Read creation, access and write timestamps from one fresh metadata snapshot when copying existing output. Output safety checks and metadata restoration remain in place.
- Public APIs and default parallelism remain unchanged. Effects on build time and memory usage depend on site content and cache usage.

## 2.1.1 — 2026-10-29

- Brush up the built-in templates: wrap long Docs site titles and position the mobile menu below the full measured header height.
- Enlarge Docs and Blog header search buttons to make them easier to tap while retaining compact header spacing. Public APIs and URLs remain supported. Regenerate sites to apply the changes and review custom CSS.

## 2.1.0

- Add optional standard-footer plain text and validated links. Text and link labels are HTML-escaped.
- Add Docs header GET search, collapsible sidebar topics with separate overview links, navigation-derived topic cards, and compact home and start-link settings. Existing defaults and public URLs remain supported.
- Add `GeneratedSiteInspector.InspectAsync` and `check-output` for fresh, read-only inspection of existing HTML, CSS and local targets. Inspection does not regenerate output or prove that it matches current sources. See [generated-output checks](docs/generated-output-checks.md) for encoding, file-type and platform limits.
- Document [Docs template settings and migration](docs/docs-template.md), including replacing HTML postprocessing while retaining site notices and links. Regenerate sites to use the new settings and review custom CSS.

## 2.0.1 — 2026-10-25

- Reduce temporary allocations during HTML escaping and tight-list rendering while preserving generated HTML, line endings and public APIs.
- Rendering time depends on content; some complex mixed-syntax inputs may render more slowly.
- Keep hydration errors from MDX islands retired by navigation out of current-page diagnostics while preserving active mismatch reporting. Browser asset fingerprints change; regenerate MDX sites after upgrading.

## 2.0.0

- Separate the shared Markdown foundation into Syntamark, using the published Syntamark 1.0.0 runtime and compiler-source artifacts from one verified pair.
- Replace the Testing `Document` getter with LithoSharp-owned read-only HTML snapshots and queries. This is a source and binary breaking change.
- Add optional analyzers for definite misuse of registered APIs, supported HTML interpolation/URLs, and references to verified catalogs. Unknown and unsupported cases do not become complete proofs.
- Add static-input and trusted-catalog `preflight`, plus the read-only `migrate testing --dry-run` report, to the Tool. See the [2.0 migration notes](docs/migration-2.0.md) for execution boundaries and examples.

## 1.1.0 — 2026-10-07

- Editor inspection shares one analysis with the CLI: opt-in Markdown
  compatibility advisories (`LIT003`/`LIT004`/`LIT005`), project-aware snapshots
  with route candidates, and an analysis-only MDX worker session that never
  loads plugins, bundles, or runs SSR.
- Minimal stdio language server plus a VS Code 0.1.0 shell: project detection
  without MSBuild evaluation, limited workspace trust, build/serve control with
  structured shutdown, debounced diagnostics, symbols, and a real-output preview.
- Docusaurus migration gains a classified route oracle, an explicit normalized
  page-set comparison, and component functional-change classifications.
- No incompatible public signatures. Markdown compatibility stays limited to the
  [documented subset](docs/known-limitations.md#markdown-compatibility).
  See the [1.1 features and upgrade notes](docs/history/release-1.1.md).

## 1.0.0

- Replace the runtime Markdig dependency with the Litho Markdown compiler. HTML,
  headings, links, assets and search text share a parsed document; persistent
  parse records are verified before reuse.
- Add stable document inspection, workspace snapshots, front matter schemas,
  navigation lookups, structured diagnostics and versioned CLI/serve output.
- Add Docusaurus migration analysis, conversion into a separate directory,
  route comparison and fingerprinted suggested edits. Configuration is never
  executed during migration; unsupported constructs require the documented steps.
- Extend the supported MDX component subset and preserve original diagnostic
  lines when processing `mdx-code-block` fences.
- Protect inspection, schema and navigation snapshots from mutation, decode
  heading text once in tables of contents, and reject symbolic migration destinations.

Public API additions preserve the existing signatures. Markdown compatibility is
limited to the [documented subset](docs/known-limitations.md#markdown-compatibility): footnotes,
definition lists and other listed Markdig extensions are not implemented.
Regenerate sites and review content warnings before upgrading. See the
[Docusaurus migration guide](docs/docusaurus-migration.md) and
[tooling compatibility policy](docs/cli.md#structured-output-and-1x-compatibility).

## 0.3.1 — 2026-09-09

- Refresh the built-in Docs and Blog layouts, typography, spacing and responsive navigation.
- Add light/dark palettes with system preference and saved reader selection.
  `SiteThemeOptions.EnableThemeSwitching` defaults to `true`; set it to `false`
  for fixed light colors without the toggle or preference scripts. Fixed dark
  colors are available through `AdditionalCss`.
- Improve skip links, keyboard focus, Escape handling and navigation without JavaScript.
- Update the shared NuGet icon and add sample screenshots to the READMEs.

Existing public signatures and routes are preserved. Generated HTML, CSS and
JavaScript change; review custom CSS after regeneration. See the
[theme configuration](docs/layout-css-contract.md#theme-switching--テーマ切り替え).

## 0.3.0 — 2026-09-08

### Added

- Typed Markdown, YAML, JSON and CSV collections, routes, references, schemas and
  source generation with build-time diagnostics.
- Dependency graphs, persistent caches, invalidation reports, artifact ownership,
  staged output transactions, quality checks, redirects and fingerprinted assets.
- Optional image transformations, .NET testing APIs, CLI/site factories and four
  project templates: Docs, Blog, empty C# layout and MDX.
- Optional MDX 3 and React with build-time HTML, page hydration, explicit islands
  and selective activation strategies.
- Versioned and multilingual Docs, multiple collections, Blog/Pages, local search,
  supported Docusaurus aliases, XML/OpenAPI reference pages and exact xrefs.
- Progressive browser navigation, opt-in offline support, sandboxed live code and
  consent-controlled analytics.

### Changed

- Publication conditions now filter legacy posts before rendering and derived
  artifact generation. Output routes and ownership receive stricter validation.
- Missing social images no longer produce dangling image metadata. Text output
  normalization and content-based search fingerprints improve reproducibility.
- Core adds AngleSharp 1.7.3. Six optional package IDs join `LithoSharp`; existing
  Markdown applications do not need to adopt them.

### Compatibility and migration

The upgrade from 0.2.0 adds no incompatible public signatures or obsolete warnings. Behavioral changes affect
previously ignored publication keys, unsafe base URLs and exact diagnostic text;
serialized output bytes also change. Follow the
[0.2.0 migration guide](docs/history/migration-0.3.md), including rollback instructions.

0.3.0 targets .NET 10. MDX alone requires Node.js 24.13.0 and explicit restore;
its lockfile pins MDX 3.1.1, React 19.2.4 and esbuild 0.25.12. Future 0.x minor
releases may change public APIs. See [Known limitations](docs/known-limitations.md)
for trust boundaries, large-site costs, browser coverage, AOT and AVIF status.

## 0.2.0

Published Core package providing Markdown-based Docs and Blog output, front
matter, custom templates and shared site customization. It remains available as
the compatibility baseline for 0.3.0.
