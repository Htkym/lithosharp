# Third-party notices

LithoSharp redistributes, or depends on, the following third-party packages.
Each remains under its own license.

## Syntamark

LithoSharp uses [Syntamark 4.0.1](https://github.com/Htkym/syntamark/tree/v4.0.1)
under the MIT license. The compiler extensions ship the netstandard2.0 DLL.
The CLI and language server use the runtime build. The original license is in
`licenses/Syntamark.LICENSE.txt`.

The parser includes character references from the WHATWG HTML Living Standard
under the BSD 3-Clause license and case-folding data from Unicode 15.1.0.
See `licenses/WHATWG.LICENSE.txt` and `licenses/Unicode.LICENSE.txt`.
The separate notice for LithoSharp's HTML data is in `licenses/WHATWG.HTML.LICENSE.txt`.

## AngleSharp

The external HTML inspector uses [AngleSharp](https://github.com/AngleSharp/AngleSharp)
under the MIT license. The packages include the original notice in
`licenses/AngleSharp.LICENSE.txt`.

## Roslyn

The CLI and API compiler redistribute Microsoft.CodeAnalysis.Common and
Microsoft.CodeAnalysis.CSharp. The tool includes the [upstream MIT license](https://github.com/dotnet/roslyn/blob/efce03834f5f09f0113627c85de5a2fab93c0950/License.txt)
in `licenses/Roslyn.LICENSE.txt` and the packages’ original notices in
`licenses/Roslyn.ThirdPartyNotices.rtf`.

## Historical YamlDotNet notices

- License: MIT
- Project: https://github.com/aaubry/YamlDotNet
- Current products do not depend on or redistribute YamlDotNet. The repository
  retains the original v18.1.0 notice for historical provenance.

## Historical SkiaSharp notices

- License: MIT
- Project: https://github.com/mono/SkiaSharp
- SkiaSharp bundles native binaries built from Google's Skia
  (https://skia.org/), which is licensed under BSD-3-Clause.
- Current products do not depend on or redistribute SkiaSharp or its native
  assets. The repository retains the original notices for historical provenance.

## Bundled redistribution notices

Historical repository-only notices are `licenses/YamlDotNet.LICENSE.txt` from
upstream v18.1.0 and `licenses/SkiaSharp.LICENSE.txt` and
`licenses/SkiaSharp.THIRD-PARTY-NOTICES.txt` from the official 4.153.1 packages.
They are not included in current distributions.

Original copyright and permission notices are preserved verbatim. Dependencies
restored separately through NuGet or npm retain their own upstream notices.

## WHATWG HTML named character references

The shared HTML literal scanner contains the 2,231 named character reference entries
from https://html.spec.whatwg.org/entities.json, retrieved on 2026-10-09.
The generated representation and provenance are recorded under eng/html/.
Upstream source code portions are available under the BSD 3-Clause license;
the complete, unchanged WHATWG notice is retained in
licenses/WHATWG.HTML.LICENSE.txt and included in the Core NuGet package.
