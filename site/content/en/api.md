---
title: API documentation
supported_version: "6.3"
---

Use `api.projects` to add .NET projects to a site. The compiler reads their public symbols and compiler XML, groups method overloads on a single page and gives each signature its own anchor.

```json
{
  "api": { "projects": ["../Library/Library.csproj"] }
}
```

The compiler needs the SDK and access to the selected projects. Use trusted projects because evaluating and building a project can run its build targets.

## Browse the package APIs

This website reads the selected NuGet assemblies and their matching XML. The Japanese pages translate the XML explanations while retaining identifiers, parameter names and signatures. A declaration with no XML explanation is marked as such.

| Library | English | Japanese |
|---|---|---|
| Core and image processing | [LithoSharp](/api/en/lithosharp/) | [LithoSharp](/api/ja/lithosharp/) |
| MDX rendering | [LithoSharp.Mdx](/api/en/lithosharp.mdx/) | [LithoSharp.Mdx](/api/ja/lithosharp.mdx/) |
| Output tests | [LithoSharp.Testing](/api/en/lithosharp.testing/) | [LithoSharp.Testing](/api/ja/lithosharp.testing/) |
| Working example | [Example](/api/en/) | [Example](/api/ja/) |

The [typed content example](/examples/en/typed-content/) links to the exact method used by the example tests.

## Review the generated reference

Follow a guide link to an overloaded method, then select an individual signature. Check the reverse link to the guide. The [compiler walkthrough](/reference/en/code-example-verification/) shows how to verify the C# code that calls the API.

## OpenAPI and change reports

Set `api.openapi` in `lithosharp.json` to local OpenAPI 3.0 / 3.1 JSON files, including output from `Microsoft.AspNetCore.OpenApi`. Bundle external references first. Local `$ref` links lead to schema pages.

Use `O:GET /items` for an operation, `S:Item` for a schema or `O:POST webhook:orderCreated` for a 3.1 webhook. Pass the same ID to `get_api_symbol` in `lithosharp mcp dist/` to inspect the request body, responses or schema properties.

Run `lithosharp api-diff --baseline previous.json --format markdown` to find changes and the guides they affect. For a .NET library, supply an earlier DLL or NuGet package.
