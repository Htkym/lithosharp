# Static content source generators

[日本語](source-generators.ja.md)

The `LithoSharp` package supplies a C# source generator and analyzers. A declared collection can produce a catalog, references and a binder for Markdown inputs.

## Package setup

Save this file as `Guide.csproj`. Add the [factory and a sample article](typed-markdown-collections.md), then run `dotnet build Guide.csproj`.

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="LithoSharp" Version="6.3.0" />
    <AdditionalFiles Include="guides/**/*.md">
      <LithoSharpCollection>guides</LithoSharpCollection>
      <LithoSharpId>$([System.String]::Copy('%(RecursiveDir)%(Filename)%(Extension)').Replace('\', '/'))</LithoSharpId>
      <LithoSharpRoute>$([System.String]::Copy('guide/%(RecursiveDir)%(Filename)/').Replace('\', '/'))</LithoSharpRoute>
    </AdditionalFiles>
  </ItemGroup>
</Project>
```

## Declaration and inputs

Mark a partial class with `StaticContentCollection`. The collection ID must match `LithoSharpCollection`. `InputRoot` resolves from the project directory. Include each article's relative name and extension in `LithoSharpId`, and use forward slashes in routes.

## Generated API

Use the generated `Catalog` to find declared routes and the `Binder` to convert input fields. The generated `Entries` members provide C# references to individual inputs. Rebuild after a rename, then review downstream C# callers as well as Markdown links.

Unrelated C# edits reuse the validated Markdown catalog. A change to a field type, an input file or its metadata can trigger validation. With `EmitStaticSiteManifest = true`, the generator still updates the compilation fingerprint. Generated types carry `GeneratedCode` and `EditorBrowsable(Never)`. You can continue to reference their members directly.

## Checked discovery and input profiles

The catalog describes the compiler inputs. It cannot prove that a file added after compilation was part of the build. Keep the declared glob and runtime discovery root aligned. Use the correct input profile when selecting OKF concepts.

## Diagnostics and dynamic content

A malformed header may produce `LSG005`. A value incompatible with the generated contract may produce `LSG006`. Dynamic inputs still need runtime validation. See [diagnostics](diagnostics.md) and [the analyzer guide](../src/LithoSharp.Analyzers/README.md).

## Diagnose a missing generated entry

Compare the source path with the collection root and the project's `AdditionalFiles` items. Build the project and locate any `LSG006` diagnostic in the original YAML. Once the entry appears, confirm its public route in the [typed collection example](typed-markdown-collections.md).
