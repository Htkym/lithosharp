# Syntamark contracts in LithoSharp

[日本語](syntamark-contracts.ja.md)

LithoSharp 6.1 uses [Syntamark 4.0.1](https://www.nuget.org/packages/Syntamark/4.0.1) for site builds, editor diagnostics, proofreading and compiler extensions. A project upgrading from 5.0 can remove its old parser source import. Restore the v6 package and rebuild the project, including any generated manifests.

## Packages and hosts

The CLI and library load the parser for their target framework. The Roslyn generator and analyzer ship the same package’s `netstandard2.0` assembly beside the compiler extensions in `analyzers/dotnet/cs`. Keep these DLLs together when testing an unpacked package. The generator calls `ScanFrontMatter` on Roslyn’s `SourceText` to locate the YAML header without parsing the body.

For a source build, [the component manifest](../eng/markdown/component.json) identifies the signed package, its upstream commit and the hashes of all three assemblies. [The intake guide](../eng/markdown/README.md) explains how to check them. Projects that call Syntamark directly can follow its [v4 migration guide](https://github.com/Htkym/syntamark/blob/v4.0.1/docs/migration-v4.md).

## Profiles and rendering

The documentation profile is `syntamark/4`. It enables YAML front matter, tables, task lists, strikethrough, autolinks, alerts, footnotes, directives and math. `commonmark/0.31.2` selects the standard body syntax. LithoSharp reads a separate header for either body profile. Changes to the parser, profile or feature set invalidate the corresponding compilation cache.

The Docs renderer reads the public syntax tree from `ParseWithSyntax`. It escapes raw HTML and executes only registered [components](markdown-profiles.md). [MDX](mdx.md) requires a separately trusted worker. The table of contents uses the published heading IDs. Syntamark assigns slugs in source order and resolves fragments with `ResolveAnchor`. An explicit `{#setup}` overrides the automatic ID. Where an older ID is still available, a hidden anchor preserves incoming links. Check published URLs when several titles compete for the same ID.

## Source positions and incomplete results

A `SourceSpan` counts UTF-16 code units in the exact input, including a BOM and both characters of CRLF. For a complete document, the heading, link and `FrontMatter.YamlSyntax` ranges already refer to the original text. When compiling a body alone, LithoSharp adds the header offset once. Included code retains its own source path and range.

`Analyze` returns the requested parts. Request `Syntax` when traversing nodes and request `UnsupportedSyntax` explicitly for compatibility advice. Check `Status`, `Coverage` and `GetAvailability` for each part. A missing tree or a resource limit cannot certify that a page is valid. The build reports [LSM013](diagnostics.md#lsm013) and preserves the last successful output if input limits prevent analysis. A duplicate footnote definition reports `LMD030`. An unresolved label reports `LMD031` and remains visible as text.

## Editing and proofreading

The [language server](language-server.md) applies each change in order, then analyzes the resulting text once at its new version. It can keep known link locations across a header edit or a same-width change to a simple link fragment. Changes to syntax, options or project generation require fresh facts. Superseded work cannot publish over a newer revision.

[Proofreading](proofreading.md) uses `ExtractProseSegments` on a document with syntax. `TextCoordinateIndex` converts code-point offsets and `ProseSegment.Map` locates the original fragments. An edit requires one exact range and the original source version. Review ambiguous findings and decoded entities such as `&amp;` manually. See [reference editing](reference-editing.md) and [known limits](known-limitations.md).

## Upgrade an editor configuration

Regenerate the project manifest with the v6 CLI. Check the selected profile before comparing diagnostics across tools. A file with duplicate headings, an explicit ID and a link below YAML front matter makes a useful fixture for both anchor resolution and source locations.
