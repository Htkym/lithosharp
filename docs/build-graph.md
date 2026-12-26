# Build stages

[日本語](build-graph.ja.md)

The site build takes a JSON configuration or a C# factory result and produces one checked set of files. The same article model supplies HTML, navigation, search sections and Markdown mirrors.

## Built-in templates

A Docs site uses the default template. Set `"blog": true` in JSON or use `BlogSiteTemplate` in C# to show article links on the home page. Neither choice changes explicit routes. A custom `index.html` replaces the generated home page.

## Markdown and typed-page inputs

By default, the build reads `content/` and `public/`. A factory can supply a nonempty `Pages` list instead of file discovery. Article titles and routes enter the navigation list. Headings supply the table of contents and section links. Relative source links resolve against the complete set of articles.

## Custom templates

Use `DocsSite.Navigation` to produce a menu from the current URL, language and available entries. A registered `Component` callback receives attributes and returns an `HtmlNode`. An optional MDX renderer supplies article nodes and browser assets. Custom code can read additional inputs, so the CLI evaluates the factory on project builds.

## Invalidation report

`lithosharp build --format json` reports `cached` when the complete output was reused. A false value can mean changed inputs, changed output or a site that requires execution. Even when `cached` is `false`, [incremental builds](incremental-builds.md) can reuse individual page snapshots, search chunks and compiler results.

## Generation report

The response includes `generatedFiles`, `outputDirectory` and `siteBasePath`. Use `--emit-deploy-manifest deploy.json` for a file-by-file inventory with content types, byte counts and SHA-256 checksums. Store that inventory outside the output and state directories.

## Trace a heading change

Rename a heading used by another article. Check the new ID in the HTML, the table of contents, links from other articles and the `headings` entry in `llms-index.json`. If the old fragment is public, preserve it with an [anchor alias](migration-6.0.md).
