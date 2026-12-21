# Upgrade to LithoSharp 5.0

> Historical instructions for v5. Use [Upgrade to LithoSharp 6](migration-6.0.md) for current package names and commands.

[日本語](migration-5.0.ja.md)

Keep your 4.x site and published output while testing the upgrade in a separate
output directory. Build with your current target first, then verify a .NET 11
build separately if you plan to switch. Compare public URLs and anchors against
a baseline captured from a successful publication.

## Update packages and tools together

Update the LithoSharp package references your site uses, the CLI and the
project templates to 5.0.0. If your project uses the `LithoSharpVersion`
property from a template, update it in the project file. Refresh any NuGet lock
files before switching back to locked restores. For a CLI installed in
`.tools`, use these commands when the release is available.

```sh
dotnet tool update LithoSharp.Tool --version 5.0.0 --tool-path .tools
dotnet new install LithoSharp.ProjectTemplates::5.0.0
```

Check the NuGet and Marketplace channels for availability. The VS Code
extension has its own 0.6.0 release target. Its bundled language server targets
`net10.0` with `RollForward=Major`, so it uses .NET 10 when available and can
also run with only .NET 11 installed. Build and preview commands need the
matching CLI and an SDK for the site. [Distribution and installation](distribution.md)

## Choose a target framework

| Site target | SDK | Runtime for running the site |
| --- | --- | --- |
| `net10.0` | .NET 10 SDK is sufficient | .NET 10 |
| `net11.0` | .NET 11 SDK | .NET 11 |

Core, Mdx, Images and Testing ship assets for both targets, and
`LithoSharp.Tool` includes `tools/net10.0/any` and `tools/net11.0/any`.
The CLI needs the ASP.NET Core shared framework for its installed target.
Generators, Analyzers and CodeFixes remain on `netstandard2.0` with Roslyn
4.14.0. The packed Docs template can be built using the .NET 10 SDK alone.
Building the LithoSharp repository or its documentation website uses its
pinned .NET 11 SDK.

The `blog`, `docs`, `empty` and `mdx` templates have a `Framework` parameter
that defaults to `net10.0`. The CLI flag is `--framework` (short form `-f`).
For a new site, choose one of these commands. On Windows use
`.tools/lithosharp.exe`.

```sh
.tools/lithosharp new docs MyDocs -o MyDocs
```

To create a .NET 11 site, use this form.

```sh
.tools/lithosharp new docs MyDocs -o MyDocs --framework net11.0
```

To retarget an existing project, set its `TargetFramework` to `net11.0` and
update CI to use the .NET 11 SDK. For MDX, restore the worker under the new
target's output directory, such as `bin/Release/net11.0/worker`. Generated
sites still deploy as static files. [MDX setup](mdx.md)

## Adopt the Syntamark 3.0.0 pair

LithoSharp pins the official Syntamark 3.0.0 runtime and matching
`Syntamark.Source` package. The runtime supplies assemblies for `net10.0`
and `net11.0`, including `InternalsVisibleTo` access for LithoSharp on
`net11.0`. The default Markdown profile remains `lithosharp-markdown/1`.

If your own project compiles `Syntamark.Source`, update its source reference
to the matching 3.0.0 package and use C# 14 or later. If the project pins an
older language version, select C# 14 with a compatible SDK. LithoSharp's
generators and analyzers already compile the source into their shipped
assemblies. [Syntamark 3.0.0 migration guide](https://github.com/Htkym/syntamark/blob/v3.0.0/docs/migration-v3.md)

## Check .NET 11 hardware and runtime behavior

- **x86 and x64.** The .NET 11 runtime baseline is `x86-64-v2`. ReadyToRun on
  Windows and Linux targets `x86-64-v3`.
  [Minimum hardware requirements](https://learn.microsoft.com/en-us/dotnet/core/compatibility/jit/11/minimum-hardware-requirements)
- **Windows Arm64.** Microsoft's runtime overview lists Large System
  Extensions (LSE) as required. The dedicated JIT compatibility article says
  the Windows Arm64 minimum remains `armv8.0-a` and includes devices without
  LSE. Check Microsoft's release notes and verify on your target hardware
  before switching. [Runtime overview](https://learn.microsoft.com/en-us/dotnet/core/whats-new/dotnet-11/runtime#updated-minimum-hardware-requirements)
  · [JIT compatibility article](https://learn.microsoft.com/en-us/dotnet/core/compatibility/jit/11/minimum-hardware-requirements)
- **URI parsing.** The .NET 11 `System.Uri` parser rejects malformed IPv6
  URLs. The compatibility probe found that `PublicMarkdownUrlResolver`
  rejected two URLs it had accepted on .NET 10, and
  `GeneratedSiteInspector` emitted `LSQ001` for three malformed inputs. The
  results matched for a `net11.0` build and a `net10.0` build rolled forward
  to .NET 11. Check absolute URLs for missing delimiters after IPv6 hosts,
  prefix lengths in IPv6 literals and octal segments in embedded IPv4 addresses.
  [URI parsing and validation](https://learn.microsoft.com/en-us/dotnet/core/compatibility/networking/11/uri-parsing-validation)
- **Development server.** `DevServer` hosts Kestrel through
  `WebApplication.CreateSlimBuilder`, so `serve` follows the stricter
  protocol checks when it runs on .NET 11. Kestrel rejects additional
  connection-specific headers in HTTP/2 and HTTP/3 and closes HTTP/1.1
  connections after requests with both `Content-Length` and
  `Transfer-Encoding`. [Kestrel protocol compliance](https://learn.microsoft.com/en-us/aspnet/core/breaking-changes/11/kestrel-strict-protocol-compliance)

With the .NET 11 SDK, `dotnet new install` verifies downloaded template
packages when NuGet signature verification is enabled. In the local feed probe
the unsigned 5.0.0 candidate installed under `signatureValidationMode=accept`
and was rejected under `require`. Repository policies may also require
signatures. Installing directly from a local `.nupkg` follows a separate path
without this download verification. Check your feed's policy and the published
package's signing status.
[Template package signature verification](https://learn.microsoft.com/en-us/dotnet/core/compatibility/sdk/11/template-package-signature-verification)

## Review CLI and build behavior

The `net11.0` process path sets `InheritedHandles = []` to limit handle
inheritance. On Windows and Linux, the long-lived MDX worker and site host use
`KillOnParentExit` and end if their parent exits. Exit handling uses
cancellation and timeouts when draining stdout and stderr. If a drain times
out, trailing diagnostics can be truncated.

The watch queue records overflow and admits barriers under the same lock.
A watch barrier covers loss recorded before it was admitted. Graceful queue
stop drains admitted changes and reports pending loss before completion. The
bounded TLA+ model checks this ordering with TLC 1.7.4. Run
`eng/verification/Test-Formal.ps1` by following the [formal verification guide](formal-verification.md).

LithoSharp uses `System.Threading.Lock`, `GeneratedRegex` and selected C# 14
and C# 15 features internally. The public API stays compatible with 4.0.0 and
exposes no `union` or `closed` types. Generated code escapes identifiers such
as `@union`, `@closed` and `@with` for C# 14 and 15 consumers. PNG encoding
and decoding use `ZLibStream` on `net10.0` and `ZLibEncoder` and
`ZLibDecoder` on `net11.0`. The compatibility probe produced identical PNG
bytes for the tested images at all four compression levels.

## Compare generated output

The .NET 10 and .NET 11 builds of the documentation website and samples
produced byte-identical HTML, search indexes, images and other static assets.
Of 6,827 generated files compared byte for byte, 6,826 matched. Three additional
manifests matched after accounting for build cache metadata.

The difference was the 24-hex-character cache revision key in the MDX sample's
`lithosharp-sw.js`. When offline Service Worker support is enabled,
`LithoSharp.Mdx` hashes its loaded assembly, which differs between targets, to
invalidate stale offline caches. The 202 cached URLs and the rest of the
script matched.

If you are upgrading from before 4.0, also review the
[OKF bundle version requirement](open-knowledge-format.md#declare-the-bundle-version)
and the [3.0 migration guide](migration-3.0.md).
