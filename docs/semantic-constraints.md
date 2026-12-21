# Document semantic constraints

[日本語](semantic-constraints.ja.md)

Use a typed header for field-level requirements and an explicit factory check for rules that depend on several documents.

## Require a field conditionally

The [website model](../site/WebsiteModels.cs) uses `ContentRequiredWhen("status", "Published")` on `SupportedVersion`. A published entry must declare the supported version. An unpublished draft can omit it.

```yaml
title: Setup
locale: en
status: Published
supported_version: "6.0"
```

Include the model in a [generated collection](source-generators.md) and test both publication states. When a header fails to bind, report the loader diagnostics and stop before using the collection.

## Check relationships between articles

A factory can compare variant IDs or required translations after loading the complete set of inputs. Validate the exact scope you publish. The website checks English and Japanese source pairs and their byte hashes in [its source validator](../site/validate-coverage.mjs).

The editor can report known field and link problems using a captured snapshot. A successful edit does not mean the factory has checked every document. Use `lithosharp build --dry-run` to validate the candidate.

## Test the publication transition

Keep `supported_version` absent in a draft fixture. Change only `status` to `Published` and confirm that the required field is reported. Add `supported_version: "6.0"` and repeat the same build. This isolates conditional validation from translation or route errors.
