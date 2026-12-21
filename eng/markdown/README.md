# Verify the pinned Syntamark package

For LithoSharp 6.0.0, the runtime and compiler extensions use the signed Syntamark 4.0.1 package. The consumer checks cover both SDKs. See [the Markdown contract](../../docs/syntamark-contracts.md) for the selected profile and heading rules.

Run the commands from the repository root. [component.json](component.json)
records the signed NuGet package, the source commit, both workflow runs and the
SHA-256 hash of each assembly.

## Check the local feed offline

```sh
node --test eng/markdown/Verify-FixedPackage.test.mjs
node eng/markdown/Verify-FixedPackage.mjs verify-fixed eng/markdown/feed
```

The verifier compares the package against the saved CI archive
`publication-artifact.zip`. NuGet adds `.signature.p7s`. Every original file
must match, including the license notices and the three Syntamark assemblies.
Use `dotnet nuget verify <nupkg> --all` to validate the signature itself.

## Check the consumers

```sh
pwsh -NoProfile -File eng/markdown/Test-FixedPackageConsumers.ps1
```

The script restores locked dependencies into an empty cache and checks that
NuGet selected `eng/markdown/feed` for Syntamark. It runs the portability tests
on .NET 10 and .NET 11. The runtime uses its matching assembly. The analyzer
and generator share one `netstandard2.0` assembly in `analyzers/dotnet/cs`.

Review each run under `artifacts/markdown-package-consumers`. Run the compiler,
template, site and installed-extension checks in normal CI. For release
packages, use `eng/Test-PackageDistribution.ps1 -SkipPack` with the final
archives in the output directory's `feed` subdirectory.

## Verify publication

```sh
node eng/markdown/Verify-FixedPackage.mjs verify-published-stable eng/markdown/feed
```

The release check verifies the [Syntamark](https://github.com/Htkym/syntamark)
tag, the successful push build on `main` and the successful NuGet publication
from that tag. It checks the GitHub release digest and downloads the exact
NuGet.org archive for comparison. The local CI archive keeps this check usable
after the GitHub Actions artifact expires.

## Select a new stable release

1. Set `syntamarkTarget` in `eng/version-matrix.json` to the published version.
2. Review the CI archive's SHA-256 digest and both workflow run IDs.
3. While the CI artifact remains available, set `GH_TOKEN` with read access to Syntamark Actions.
4. Stage the package in a new directory.

```sh
node eng/markdown/Verify-FixedPackage.mjs stage-published-stable <version> <ci-run-id> <publish-run-id> <ci-archive-sha256> <new-directory>
```

`STAGED_NOT_ACCEPTED` means the downloaded package passed the publication checks.
Review the staged files and verify the NuGet signature before selecting them.

1. Preserve the previous manifest and CI archive under `history/<previous-version>`. Keep published packages in `feed`.
2. Copy the staged `component.json`, `publication-artifact.zip` and `feed/Syntamark.<version>.nupkg` into `eng/markdown`.
3. Update `SyntamarkComponentVersion` in `Directory.Build.props` and regenerate the affected NuGet lock files from the published package.
4. Run the local, consumer and publication checks above. Review the changed lock files and license notices.
