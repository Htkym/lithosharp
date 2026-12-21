---
title: Typed content and references
supported_version: "6.0"
---

Use a C# model when a collection needs more structure than a title and a body. This site groups its two examples under one model, `ExampleFrontMatter`.

## Declare the input contract

Add the `LithoSharp` package and pass your Markdown inputs to the compiler as `AdditionalFiles`. Set `LithoSharpCollection`, `LithoSharpId` and `LithoSharpRoute` for each file. Mark a partial class with `StaticContentCollection` to generate the catalog and binder.

The example schema requires a title and locale. A published example also needs a supported version. Compare the [C# model](https://github.com/Htkym/lithosharp/blob/main/site/WebsiteModels.cs) with the [published example](/examples/en/typed-content/).

## Convert a collection to pages

`MarkdownContentCollectionLoader<T>.FromCatalog` reads the catalog and invokes the generated binder. Check the result before using the collection. Call `ToPages` with a body selector and an explicit publication time, then add the returned sources to `DocsSite.Pages`.

The snippet on the example page uses a `csharp verify` fence. The compiler reads the indicated C# file and checks it before publishing. The example tests compile the same source.

## Find the source of a binding error

A published example requires `supported_version`. If the build reports an incompatible value, check the original YAML against the model and rebuild. See [conditional field requirements](/reference/en/semantic-constraints/) for a draft-to-publication test.
