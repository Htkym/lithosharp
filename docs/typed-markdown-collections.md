# Typed Markdown collections

[日本語](typed-markdown-collections.ja.md)

Use a typed collection when a group of articles shares a C# contract. For ordinary pages, the [JSON configuration](docs-template.md) needs no model.

## Site generation integration

Use the [sample project file](source-generators.md#package-setup) and put this factory in `GuideFactory.cs`. The model requires a title and turns a draft flag into a publication decision.

```csharp
using LithoSharp;
using LithoSharp.Content;
using LithoSharp.Pages;

[StaticContentCollection(typeof(GuideHeader), typeof(ContentEntry<GuideHeader, string>),
    "guides", InputRoot = "guides")]
public static partial class Guides { }

public sealed class GuideHeader
{
    public required string Title { get; init; }
    public bool Draft { get; init; }
}

public sealed class GuideFactory : ISiteFactory
{
    public async Task<DocsSite> CreateAsync(SiteFactoryContext context,
        CancellationToken cancellationToken = default)
    {
        var loader = MarkdownContentCollectionLoader<GuideHeader>.FromCatalog(
            Guides.Catalog, context.ProjectDirectory,
            entry => new PageMetadata(entry.FrontMatter.Title, draft: entry.FrontMatter.Draft),
            Guides.Binder);
        var loaded = await loader.LoadAsync(cancellationToken);
        if (!loaded.IsSuccess || loaded.Collection is null)
            throw new InvalidDataException(string.Join("\n", loaded.Diagnostics.Select(d => d.Message)));

        var pages = loaded.Collection.ToPages(entry => entry.Body, DateTimeOffset.UtcNow).ToArray();
        if (pages.Length == 0)
            throw new InvalidDataException("No published guides.");
        return new DocsSite { Pages = pages };
    }
}
```

A nonempty `DocsSite.Pages` list becomes the complete set of manuscripts. Include any ordinary articles in that list too. Use a fixed publication time for reproducible builds that depend on a release window.

## Markdown profiles and static components

The same Markdown renderer processes every guide. Register a `DocsSite.Component` callback if a document contains a named component. Validate attributes with a generated binder and return an `HtmlNode`. See [Markdown and components](markdown-profiles.md).

## Generated aggregate pages

An aggregate page is another `GuideSource`. Generate its Markdown from the entries selected for publication. Give it a unique source path and a unique output route. Filter drafts before listing pages or computing totals.

## File discovery and identity

Declare inputs with `AdditionalFiles`. Match the input root, collection ID and route metadata between the declaration and the project. Include directory names in the ID so two chapters can both use `intro.md`. The runtime loader compares discovered inputs with the compiled catalog.

## Front-matter delimiters

Typed articles begin with a YAML mapping between separate `---` lines. Use UTF-8. A plain article with no front matter can supply its title with a leading H1, but the required fields of a typed collection still apply.

## Code inclusions and body analysis

Use [verified code fences](code-example-verification.md) for C# snippets. A `file` reference names a C# source relative to the document. For a virtual guide, keep its `Path` consistent with the configured `contentDir` so the compiler can resolve the file.

## YAML rules

Use string keys, one value per key and scalars appropriate for the destination type. Quote version numbers intended as text. Duplicate keys, aliases and a non-mapping root fail validation.

### Reader, writer and attribute migration

Use `ContentName` for an explicit field name and `ContentIgnore` for fields outside the input contract. `ContentRequiredWhen` can make a field mandatory for a particular state. Review [constraints](semantic-constraints.md) before migrating a custom rule.

## Diagnostics and failure behavior

Inspect `IsSuccess` and the diagnostic list before consuming the collection. Correct an invalid header in the source and rebuild the catalog after changing the input set. See [diagnostics](diagnostics.md).

## Example

Create `guides/setup.md` and run `lithosharp build Guide.csproj`. The example publishes `guide/setup/index.html`.

```markdown
---
title: Setup
draft: false
---
# Setup

## Install

Install the CLI.
```

## Compare an edit with a route change

Run `lithosharp serve Guide.csproj`. Edit a sentence in `guides/setup.md` and check the preview. Then add another registered article. A body edit can reuse the factory assembly, while a new generated route requires the catalog to be rebuilt. See [incremental builds](incremental-builds.md).
