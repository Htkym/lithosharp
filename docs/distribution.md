# Distribution and installation

[日本語](distribution.ja.md)

The nine NuGet packages target LithoSharp 5.0.0. The independently versioned
VS Code extension targets 0.6.0. Check [NuGet](https://www.nuget.org/packages/LithoSharp)
and the [VS Code Marketplace](https://marketplace.visualstudio.com/items?itemName=htkym.lithosharp)
for availability.

## NuGet packages

Use matching versions of the packages your project needs: `LithoSharp`,
`LithoSharp.Generators`, `LithoSharp.Images`, `LithoSharp.Tool`,
`LithoSharp.Testing`, `LithoSharp.Mdx`, and `LithoSharp.ProjectTemplates`.
Optional `LithoSharp.Analyzers` and `LithoSharp.CodeFixes` use the same version.
The tool and templates are separate packages.

Install only what the site uses. Core is the runtime; Generators add typed static
content; Images and MDX are optional generation extensions; Testing is for tests;
Analyzers and CodeFixes are compiler/IDE additions. Templates scaffold projects
and are not a runtime dependency.

Core, Mdx, Images and Testing ship both `net10.0` and `net11.0` assemblies.
The Tool includes `tools/net10.0/any` and `tools/net11.0/any` and uses the
matching .NET and ASP.NET Core shared frameworks. Generators, Analyzers and
CodeFixes target `netstandard2.0` and use Roslyn 4.14.0. The .NET 10 SDK can
build `net10.0` sites with these packages. Building for `net11.0` requires
the .NET 11 SDK.

Core depends on the published Syntamark 3.0.0 runtime, and Generators and
Analyzers embed source from the matching `Syntamark.Source` package.
C# 14 or later is required when compiling that Source package directly.
A normal LithoSharp site consumes the compiled packages. The default profile
remains `lithosharp-markdown/1`. To opt into CommonMark or the documentation
profile, see [Markdown profiles](markdown-profiles.md).

Core no longer installs SkiaSharp or native image libraries. It references and
copies existing image files without decoding them. `LithoSharp.Images` provides
optional, bounded PNG processing. Register existing JPEG, WebP and AVIF files or
prepare those formats separately; see [assets and images](assets-and-images.md).

```sh
dotnet new install LithoSharp.ProjectTemplates::5.0.0
dotnet tool install LithoSharp.Tool --version 5.0.0 --tool-path .tools
```

The `blog`, `docs`, `empty` and `mdx` templates default to `net10.0`.
Choose `--framework net11.0` when creating a project for .NET 11.
See the [Quick Start](quickstart.md) to create and serve a site, and the
[5.0 migration guide](migration-5.0.md) before updating an existing project.
The 5.x Core package validation baseline is 4.0.0.

## VS Code extension

```sh
code --install-extension htkym.lithosharp@0.6.0
```

The portable extension supports Windows x64, Linux x64 and macOS arm64. It
includes the compiled extension, the framework-dependent language server and
its managed dependencies, and MDX worker source with its lockfile. The
bundled 5.0.0 language server targets `net10.0` with `RollForward=Major`.
It uses .NET 10 when installed and can run on .NET 11 alone. Build and preview
commands also need a matching LithoSharp.Tool and the SDK for your site's target.

Use `LithoSharp: Select Project`, `LithoSharp: Build`, and
`LithoSharp: Open Preview`. See the [extension guide](../extensions/lithosharp-vscode/README.md)
for settings and troubleshooting.

## MDX worker restore

Markdown-only sites and diagnostics need no Node.js. MDX requires Node.js
24.13.0 and an explicit worker restore.

For editor diagnostics, run `LithoSharp: Restore MDX Worker`. The extension
copies bundled source into hash-named extension storage and restores the locked
dependencies there with `npm ci --ignore-scripts --no-audit --no-fund`.
Restored `node_modules` are not included in the extension.
`lithosharp.workerDirectory` overrides the worker location; changing it requires
`LithoSharp: Restart Language Server`.

For site builds, use the CLI's `restore-mdx` command as described in the
[MDX guide](mdx.md). Building, serving and typing do not automatically restore
npm dependencies. Workspace trust is required for commands that execute code or
install dependencies.

## Manual language-server use

The bundled server runs as `dotnet LithoSharp.LanguageServer.dll` with its
`deps.json`, `runtimeconfig.json`, managed dependencies and worker source kept
together. It is not a separate NuGet package. Trimming, single-file publication
and Native AOT are unsupported. See the [language-server protocol](language-server.md)
for custom clients and [known limitations](known-limitations.md) for platform
and execution boundaries.
