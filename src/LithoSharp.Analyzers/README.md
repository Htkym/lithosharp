# LithoSharp.Analyzers

[English](https://github.com/Htkym/lithosharp/blob/main/src/LithoSharp.Analyzers/README.md) | [日本語](https://github.com/Htkym/lithosharp/blob/main/src/LithoSharp.Analyzers/README.ja.md)

LithoSharp checks C# content schemas and generated references at compile time. The analyzer targets netstandard2.0 and Roslyn 5.0. It inspects metadata without executing site factories, user getters or Core runtime code.

## Install and use

The `LithoSharp` package includes the analyzer, source generator and IDE code fixes. Add this reference to the consuming project's `ItemGroup`.

```xml
<PackageReference Include="LithoSharp" Version="6.1.0" />
```

## Analysis scope

`Known` values are bounded compiler facts. `Closed` coverage belongs only to the lookup or owner described by a rule. `Deferred`, `Open`, `Stale` and `Unavailable` do not prove validity. Unknown values, unsupported expressions, user-defined lookalikes/conversions and exceeded limits remain unproven. Generated code is excluded.

Constants, supported conversions, string concatenation, unformatted string interpolation, single local assignments and finite branches may produce up to eight known values. Every value must violate the selected guard before an Error is reported. Mixed valid/invalid sets do not produce that Error. Properties, mutable/readonly fields, arbitrary calls, formatting, loops, ref escapes and exceptional control flow can prevent local-value analysis. A null-forgiving `!` preserves known facts but does not prove an unknown value.

Use normal Roslyn configuration, `.editorconfig`, `NoWarn` or original-source pragmas to configure individual diagnostics. Suppression does not remove runtime guards. A clean build does not validate the whole site: run generation and [output quality checks](https://github.com/Htkym/lithosharp/blob/main/docs/generated-output-checks.md) too. YAML/schema diagnostics remain owned by the Generator.

### LSA1001

Error: all known arguments to `SiteUrl.FromAbsolute(string)` are invalid. Use an absolute HTTP(S) URL without whitespace, control characters or backslashes.

### LSA1002

Error: known arguments violate registered route or URL guards. `SiteUrl.ForFile`, `SiteUrl.ForDirectory`, `SiteRoute.ForFile` and `SiteRoute.ForDirectoryIndex` check relative paths and optional base URLs. Avoid traversal, reserved device names, invalid percent/UTF-8 encoding and invalid bases. Empty directory routes are valid.

`SiteUrl.FromRoute`, `StaticSiteManifest.GetUrl(string)` and the route argument of `ContentRef<TEntry>` reject a definitely null argument. `ContentRef<TEntry>.GetUrl(baseUrl)` checks an explicit base URL: null or omission preserves the existing route; an empty/relative base or one containing a query or fragment is invalid. These checks do not establish receiver non-nullness, call reachability or route/catalog membership.

### LSA1101

Info: the contents passed to `Html.UnsafeRaw(string)` cannot be determined statically. Review the raw output. This reports unverified content and does not assert a vulnerability.

### LSA1102

Inserting rendered HTML into a quoted attribute is an error. This includes `Html.UnsafeRaw(...).ToHtmlString()` and `ToHtml()` on an `HtmlNode` with a known nonempty tag. Use `HtmlAttributeValue` to encode attribute text.

### LSA1103

Error: interpolation appears in a known tag name, attribute name or unquoted attribute value. Add an appropriate quoted attribute or change the template manually. There is no automatic quote fix.

### LSA1104

The analyzer warns when `Html.Encode`, `HtmlNode.Text(...).ToHtml()` or `HtmlAttributeValue` appears in script or style text, or a quoted event handler or style attribute. Serialize the value for the target JavaScript or CSS context.

Context checks support direct and finite flow-composed interpolated strings reaching `Html.UnsafeRaw(string)`. Unknown holes, formatting/alignment, comments, malformed prefixes, foreign SVG/MathML and unsupported parsing modes can prevent later definite diagnostics. Direct templates allow 65,536 source/decoded UTF-16 units, 256 holes and 128 characters per tag/attribute name; composed shapes allow eight alternatives and 513 pieces each. Exceeding a limit leaves analysis Deferred.

### LSA1105

Error: statically known HTML has a base-independent URL violation under the runtime `LSQ001` rules: an empty resource URL, malformed explicit absolute scheme, unsupported absolute scheme or HTTP(S) userinfo. Correct the URL at the reported original C# location.

Supported inputs include normal/verbatim/raw literals, built-in string additions, source string constants, known locals/captures, finite branches and unformatted string-only interpolation. Parsing and mapping back to the original source must be complete for every value and origin. Cross-piece/ambiguous locations, incomplete parsing and exceeded limits remain Deferred. A direct literal expression admits at most 64 leaves; HTML input is bounded to 65,536 decoded UTF-16 units, 655,360 source units, 8,192 nodes and depth 128.

Checks cover supported unnamespaced resource attributes, accepted `srcset` candidate URLs and inline CSS URLs in active style attributes/elements, including top-level stylesheet `@import` strings. Inert template content is excluded. CSS parsing must also be complete. Relative/protocol-relative URLs, external stylesheets, base/canonical policy, site membership, anchors, image selection and general browser conformance require separate checks. No base URL or site graph is guessed.

### LSA1201

Error: every known path in `Guides.Manifest.GetUrl(path)` is absent from the same fresh Closed generated lookup. Opt into that lookup with `EmitStaticSiteManifest = true`, and use a declared exact public path or add the missing declaration.

Mixed present/missing values, unknown arguments, receiver aliases, custom factories, metadata-only manifests and ordinary catalogs are Deferred. Queries, fragments and URL resolution are outside this ordinal path lookup. A collection catalog does not establish site publication, anchor or asset coverage.

### LSA1202

Error: a fragment is definitely missing from another page in the same compiler-owned fixed HTML plan. Declare a top-level static partial class with `FixedHtmlSite`, and parameterless static `IHtmlContent` methods with `FixedHtmlPage`:

```csharp
using LithoSharp;
using LithoSharp.Content;

[FixedHtmlSite("https://example.com/")]
public static partial class Pages
{
    [FixedHtmlPage("source.html")]
    private static IHtmlContent Source() => Html.UnsafeRaw("<a href='/target.html#intro'>Intro</a>");

    [FixedHtmlPage("target.html")]
    private static IHtmlContent Target() => Html.UnsafeRaw("<h1 id='intro'>Intro</h1>");
}
```

Both bodies must be fully mapped literal `Html.UnsafeRaw(string)` calls in a fresh plan. Supported links are unnamespaced `a`/`area` site-root hrefs with no query and a nonempty fragment. Decoded `id`/`a name` values compare ordinally; plus signs are not spaces. Add the target anchor or correct the link.

Other pages, missing targets, relative/external/fragment-only URLs, static constructors, stale/incomplete inputs, scripts, iframe/srcdoc and custom/foreign markup remain Deferred. At most 64 pages are supported. The plan owns its declared output; built-in output names, including `index.html`, must not collide. General `StaticSiteManifest.AnchorCoverage` remains Open. There is no CodeFix.

### LSA1205

Info: the generated manifest's fingerprint differs from current compiler inputs. Rebuild generated catalogs after changing declarations or inputs. Route absence remains Deferred while the lookup is stale. Explicit static constructors, including those in another partial declaration, make the collection Unavailable. Unreadable inputs, unsupported references and exceeded limits also prevent definite absence. Fingerprinting supports at most 8,192 source/additional inputs and 8,388,608 framed text units.

### LSA1401

Info: a direct string literal in a verified fresh Closed `StaticSiteManifest.GetUrl(string)` has one equivalent generated `PageRef`. The bundled CodeFix replaces only that argument with its fully qualified `Route.PublicPath`. It preserves the receiver, overload and runtime guard and revalidates current inputs. Ambiguous, stale, handwritten, side-effecting and unproved references receive no fix. See the [CodeFix guide](https://github.com/Htkym/lithosharp/blob/main/src/LithoSharp.CodeFixes/README.md) for FixAll limits.

### LSA1402

Error: a known entry ID is paired with a different valid route in the same uniquely selected fresh Closed generated catalog. Select the catalog through `Catalog.CollectionId`, and use the declared route or generated reference. The route is the primary location and the entry ID is related.

Missing/unknown IDs, ambiguous scopes, handwritten/Open/Stale/Unavailable catalogs, selector aliases, non-null or unknown base URLs, dynamic routes and user conversions do not produce this Error. Invalid route syntax is `LSA1002`. This does not establish final publication, anchor or asset coverage. There is no CodeFix.

### LSA9001

Enable `RequireStaticCoverage` with `dotnet_diagnostic.LSA9001.severity = error` in `.editorconfig`. This rule is disabled by default. It reports the scope and reason when the analyzer cannot prove the inputs to a `StaticSiteManifest.GetUrl(string)` lookup. A fresh Closed manifest and known string candidates satisfy the policy. See `LSA1201` for missing routes.

## Check the v6 installation

A consumer that references `LithoSharp` 6.1.0 already has the analyzer. Remove the old standalone reference, restore and build the consuming project. For a missing diagnostic, check the file's `AdditionalFiles` metadata and the rule's configured severity before changing the schema.
