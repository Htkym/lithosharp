---
title: Documentation, languages and search
supported_version: "6.1"
---

Set `site.language` to the site's default language. A C# factory can set `GuideSource.Language` on individual pages. Here, `en/quickstart/` and `ja/quickstart/` are two complete documents. The language control uses the shared document ID to find the other translation.

## Navigation and aliases

`DocsSite.Navigation` receives the current URL, language and all resolved entries. The menu groups those entries by collection. It uses `HtmlNode` to mark the current page, open its group and link to the matching language.

A heading such as `## First steps {#setup}` fixes its anchor at `setup`. Assign an older ID to that anchor through `GuideSource.AnchorAliases` when moving an existing document. The link check catches a missing target during generation.

## Search

Set `template.enableHeaderSearch` to `true`. Local search opens a matching section within a published article. To check a translated site, test a heading in each language and follow its result from the public base path.

## Keep translated sections reachable

Give the English and Japanese versions of an installation section the same explicit ID, such as `{#install}`. Test the two URLs independently. The page path selects the language and `#install` selects the section.

## Configure languages and groups

List navigation groups in display order under `sidebar` and language prefixes under `locales`. A page offers a language switch only when its translation exists. See the [JSON example](/reference/en/cli/).

Run `lithosharp translation verify --strict` to find missing translations and differences in headings, code examples and API symbols. Save the reviewed revisions with `lithosharp translation record`.
