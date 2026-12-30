# Generate an API reference and verify code examples

[日本語](code-example-verification.ja.md)

Select a trusted .NET project or XML solution in `lithosharp.json`. The build invokes the .NET SDK and Roslyn. It can execute project build targets. Use only projects you trust.

```json
{
  "site": { "title": "Reader guide", "baseUrl": "https://example.org/guide/" },
  "api": { "projects": ["../Reader/Reader.csproj"] }
}
```

## Connect a guide to the API

Assume `Reader.Document` is public, has a parameterless constructor and exposes a `Title` property. Add this source under `content/`.

````markdown
---
title: Read a document
sharpdeps:
  symbols: ["Reader.Document"]
---
# Read a document

```csharp verify
var document = new Reader.Document();
System.Console.WriteLine(document.Title);
```
````

The build resolves `sharpdeps.symbols` against the selected projects. A guide shows related API links, and an API page links back to the guides that explain it. An inline code span naming an unambiguous symbol can also establish a link. Use a full documentation ID to select an exact overload when a name is ambiguous.

Each method family has a single reference page. Each signature has a separate anchor. Roslyn supplies type information, nullability and generic constraints. XML comments supply descriptions and inherited documentation. A source link requires a resolvable source file and Git revision.

## Compile a code block

A `csharp verify` fence compiles in memory with the selected references. A compiler diagnostic points to the code in the Markdown source. During a build, a plain `csharp` fence only displays code. Compilation does not execute the snippet or assert its runtime behavior.

To include existing code, put an empty fence in the article. Resolve the file relative to the article.

````markdown
```csharp verify file="../examples/ReaderExample.cs" region="ReadDocument"
```
````

Provide a single complete region whose contents compile as a standalone example. The region must be in an allowed C# source file. See [the example used by the website](../site/examples/en/typed-content.md) and [its executable tests](../site/checks/ExampleTests.cs).

## Find examples affected by API changes

Run the build after a signature change. A removed declaration can fail a symbol link, a verified snippet, or both. Review the API page's guide links, inspect compiler diagnostics and run tests for any behavior that compilation cannot establish.

## Check that the example is compiled

In a copy of the example, replace `document.Title` with a nonexistent member and run `lithosharp build --dry-run` from the guide directory. Check that the error points back to the fence. Restore the member and build again. A verified fence checks compilation. Use a test project to exercise behavior.

## Run trusted examples

`lithosharp test-examples MyDocs --timeout-seconds 30 -c Release` runs examples in child processes. Use `--filter` to select source paths. Only run trusted code. A child process can still read files, use the network and change your machine.

````markdown
```csharp verify run
Console.WriteLine(6 * 7); // => 42
```
````

An expected output comment also opts the example into `test-examples`. A fence with `test="Store.Tests.CartTotals"` delegates to the selected test. Pass the test `.csproj` as the project or list it in `api.projects`. If several projects are listed, exactly one path must end in `Tests.csproj`. A mismatch or timeout produces `LSDOC301` at the source fence. Building, previewing and MCP snippet checks never execute these examples.

## Prepare a migration guide

Compare a DLL or NuGet package with the configured `api.projects`. For an OpenAPI 3.0 or 3.1 JSON baseline, the command reads `api.openapi` instead. Use `--current` to select a different input of the same kind.

```sh
lithosharp api-diff MyDocs --baseline previous.nupkg --format markdown
lithosharp api-diff MyDocs --baseline previous.json --format json --fail-on-breaking
```

In JSON output, `changes` lists API changes. Each `impacts` entry gives the `id`, change `kind` and the original `path`, `line` and `column` in a guide or published [OKF note](open-knowledge-format.md). Check `sharpdeps.symbols`, inline code and links to the published API. Use [operation and schema IDs](cli.md#publish-an-openapi-reference) for OpenAPI pages.

For .NET comparisons, LithoSharp also checks verified C# fences. The location accounts for the YAML header and fence indentation. A snippet included from another file points to the fence that includes it.

With `--fail-on-breaking`, a referenced change of kind `removed`, `signature` or `visibility` returns exit code 1. An unreferenced breaking change still appears in `changes` and does not trigger that exit code.

## Highlight lines without browser scripts

For example, `csharp {1,4-6}` highlights the first line and lines four through six. The build emits CSS classes for C#, JSON, YAML, shell, PowerShell, TypeScript, JavaScript, XML and HTML. Copying the example or reading the Markdown mirror gives you the code without the highlighting markup.
