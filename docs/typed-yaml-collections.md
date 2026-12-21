# Migrate a YAML collection

[日本語](typed-yaml-collections.ja.md)

The v6 built-in collection loader reads YAML front matter in Markdown. A directory of standalone `.yaml` or `.yml` files needs an explicit importer or a conversion step.

## Define and load a collection

For an article mapping, move the prose into the body of a Markdown file. Preserve metadata under the YAML delimiters. Keep stable source names and assign public routes explicitly if old URLs must survive.

```markdown
---
title: Setup
draft: false
---
# Setup

Run the installer.
```

Use [the typed collection example](typed-markdown-collections.md) to bind the header. If you retain a standalone YAML source, parse it in trusted project code and create a `GuideSource` for each record. Keep the parsing rules and dependencies in that project.

## Identity, validation and failures

When migrating a sequence, give every record a distinct ID and route. Reject duplicates and invalid metadata before publishing. Test an empty title, a draft, a duplicate route and a renamed input. Compare the result with the [existing public site](generated-output-checks.md).

## Check one record before converting a directory

Convert a record whose old route is already public. Build a candidate and open that address, then check the title in `llms-index.json` if mirrors are enabled. Repeat with a draft and confirm the draft is absent from the public set.
