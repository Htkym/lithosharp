# LithoSharp website source

[日本語](README.ja.md)

The website combines the English and Japanese handbook, repository documentation, examples, knowledge articles and API reference in one `DocsSite`. To create a new site, see the [Quick start](../docs/quickstart.md).

## Build the website

Use the SDK specified in `site/global.json`, Node.js and PowerShell 7. After version 6.1.0 is available from NuGet, run this command from the repository root.

```powershell
./site/Build.ps1 -BaseUrl https://htkym.github.io/lithosharp/
```

For a local candidate, provide the package feed and the matching version. Give each set of packages a fresh, short work directory outside the website.

```powershell
./site/Build.ps1 -LithoSharpVersion 6.1.0 -PackageFeed @('artifacts/packages', 'eng/markdown/feed') -WorkDirectory .tmp/site-work -Output .tmp/site-output -BaseUrl https://htkym.github.io/lithosharp/
```

The script restores both package consumers with isolated locks and installs the selected CLI. It runs the example tests and one `lithosharp build`. That build compiles the published snippet and validates the staged output. The script also checks navigation, language pairs, old anchors, API translations, Markdown mirrors and every entry in the deployment manifest. It leaves publication to the Pages workflow.

## Maintain the translations

Edit a page in `content/en` and its counterpart in `content/ja`. Check the pair together before recording the new byte hashes in `translation-reviews.json`. Use LF line endings. Keep the review origin explicit.

For canonical repository guides, run `node site/update-documentation-inventory.mjs --write` after reviewing both languages. Record the matching source paths and hashes in `reference-translation-reviews.json`. The website reuses the source documents directly.

`PublicApiDocumentation` reads declarations from the selected packages and the compiled example. The matching XML explains the exported declarations. The build exports the selected prose under `api/english-units.json` in the work directory. Translate new units under `api/ja`, preserving parameter names, code and XML placeholders. Update `api/translation-reviews.json` only after comparing the two versions.

The build reads the review records without modifying them. Keep credentials, private proofreading output and NuGet caches outside the public input directories.

## Check the published Markdown index

Open `llms-index.json` in the site output. Find the English and Japanese entries under `overview/` and `reference/`. Resolve each `url` below the configured base path and compare its `bytes` with the generated Markdown file. Keep old fragments in `anchor-aliases.json` when renaming a heading.
