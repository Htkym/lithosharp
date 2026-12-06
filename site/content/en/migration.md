---
title: Upgrade to LithoSharp 5.0
supported_version: "5.0"
prerequisites: [introduction]
---

## Upgrade from 4.x

Update the LithoSharp packages your site uses, the CLI and the project
templates to 5.0.0 together. The templates keep `net10.0` as the default and
offer `--framework net11.0` when creating a site. An existing `net10.0`
site can keep using the .NET 10 SDK. Retargeting to `net11.0` requires the
.NET 11 SDK and runtime.

LithoSharp uses the published Syntamark 3.0.0 runtime and matching Source
package. If your own project compiles `Syntamark.Source` directly, use
C# 14 or later. Review .NET 11 hardware and runtime changes before retargeting.
See the [complete 5.0 migration guide](https://github.com/Htkym/lithosharp/blob/main/docs/migration-5.0.md).

## Upgrade from 3.x

LithoSharp 4.0 introduced a required version declaration for OKF bundles. For
each bundle, add a root `index.md` with quoted `okf_version: "0.2"` to keep the
previous rules. Choose `"0.3"` only after reviewing changes to relative paths,
verification and timestamps. Run `lithosharp okf validate --input knowledge`
before generating the site. Ordinary Markdown does not require this declaration.
See the [OKF guide](../knowledge/) for details.

## Upgrade from 2.x or earlier

Use the [complete 3.0 migration guide](../../reference/en/migration-3.0/)
before upgrading an existing site. The guide covers the fixed Syntamark pair,
native YAML and content attributes, strict DTO binding, optional PNG processing,
explicit social images, Markdown profiles, typed components, acquired editor
schemas, cache compatibility and verification evidence.

The migration replaces YamlDotNet attributes with `ContentName` and `ContentIgnore`.
Core image registration becomes separate from optional image processing. The
legacy Markdown profile remains the default; select the documentation profile
explicitly when adopting directives. Keep a new output directory and compare URLs
and anchors against a successful published baseline.
