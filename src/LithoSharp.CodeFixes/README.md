# LithoSharp.CodeFixes

[English](https://github.com/Htkym/lithosharp/blob/main/src/LithoSharp.CodeFixes/README.md) | [日本語](https://github.com/Htkym/lithosharp/blob/main/src/LithoSharp.CodeFixes/README.ja.md)

The `LithoSharp` package includes the analyzer, generator and IDE fix. The fix uses the Roslyn 5.0 Workspaces API. The compiler can run the analyzer and generator without loading Workspaces or executing Core runtime code.

```xml
<PackageReference Include="LithoSharp" Version="6.1.0" />
```

LSA1401 replaces only a direct literal of a verified fresh Closed manifest with the unique generated PageRef's `Route.PublicPath`. The original `Manifest.GetUrl` receiver, overload and runtime guard remain. Generated Pages initializers must all be canonical pure references to the verified immutable catalog. Open, stale, ambiguous, handwritten, side-effecting and unproved references receive no fix.

The action revalidates current compiler inputs and refuses stale workspace snapshots. Standard CodeAction preview and undo apply. Document, project and solution FixAll prove every target using its original project compilation and apply the independent literal replacements atomically. An unproved target or any intervening solution edit prevents the whole action. Project and solution actions also refuse linked files and diagnostics without an editable original source document. Existing fresh-manifest proof limits, including unsupported compilation references, still apply. Missing routes, raw HTML, headings and arbitrary URL expressions are never repaired by guessing.

See the [analyzer guide](../LithoSharp.Analyzers/README.md) for the diagnostic rules.

## Verify a route fix

After applying the LSA1401 fix, rebuild and compare the URL in the rendered link with the previous publication. If the fix disappears after a file move, regenerate the catalog and check whether the target still has exactly one matching reference.
