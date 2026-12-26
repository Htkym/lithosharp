# Performance measurements

For the v6 Markdown CLI, see [measured build, preview and search results](../../docs/performance.md). Use `python eng/measure_guide.py <native-cli> <guide-directory> --count 15` for a prepared fixture. Record the filesystem and process launch method alongside the raw JSON. The site-generation comparison below measures a separate workload.

Reserve the shared machine before a measurement campaign. Use fresh, short output paths. Record the exact SDK, runtime, commit and input hashes with every observation.

## Comparing the release with a candidate

Run `python eng/compare-site-generation.py --framework net10.0 --sdk 11.0.100 --runtime 10.0.16 --output <new-directory>` with an installed runtime. The default baseline is v5.0.0 at `aba89217e8177fb73371c19290cedcb6cfa5425b`. The runner builds each revision against its own project and lockfile. Revisions with the legacy generator use their checked-in harness. The report records source hashes for each revision and checks that the final input files match across the four observations in A/B/B/A order.

The release harness reads its corpus before timing generation. The v6 harness includes input discovery, parsing, link and asset checks, search indexing and publication. The outputs also differ because v6 emits a different site. Read the raw durations as measurements of those two workloads. The comparison alone cannot establish a speedup for identical work. Add `--candidate-only` for a single observation.

The site harness accepts 100, 1,000, 5,000 or 10,000 articles. The `blog` and `docs-api-verify` profiles read a JSON project. The `typed-docs-quality` profile supplies typed pages. For `docs-api-verify`, the harness creates a .NET 10 and .NET 11 library and 50 C# examples that call its public method. The build places the compiler companion next to the harness.

```powershell
dotnet run --project benchmarks/LithoSharp.Performance --framework net11.0 -c Release -- --profile docs-api-verify --size 100 --scenario all --smoke --output .tmp/api-smoke/result.json
```

Use a fresh output directory. All three profiles run five scenarios. The clean build starts without published output. The warm build starts another compiler with the same on-disk output. The no-op build reuses that compiler. The last two scenarios edit one article and change the site footer.

After timing, the harness hashes every public file. The warm and no-op outputs must match the clean build. With `--smoke`, the harness also compares each distinct input with an independent in-memory build. `OutputSha256` covers the sorted relative paths and file hashes. `SearchChunkCount` counts all binary search chunks. `SearchSectionChunkCount` counts only `search/s*.bin`. Generated nodes count parsed articles, and invalidated nodes count articles whose published bytes changed. The elapsed time includes compiler subprocesses. Allocation and working set measurements cover the harness process only.

## Repeated runs

`Measure-CompilationStage.ps1` records a prepared restore or C# build. Supply `PreparedState`, `InputPath` and the built harness as `OutputArtifact`. Use a fresh project for `first`, preserve successful outputs for `no-change`, and apply the declared source or schema edit before measuring a change. The output records the SDK, arguments, hashes, duration, build log and binlog. Compilation includes source generation.

Use `Run-PerformanceMatrix.ps1` to compare compatible revisions that can build identical measurement sources. Fill in `matrix.example.json` with both commits, the SDK, the actual scope of each target and the successful compilation receipts. The driver verifies source and binary identities, alternates execution order and preserves failed attempts. A timeout of zero disables the per-process deadline.

`Measure-IncrementalScenarios.ps1` accepts a prebuilt Markdown or MDX harness. Select `-Scenarios all` to run the sequence in one process. Supply the restored worker with `-WorkerDirectory` for MDX. The MDX report includes worker starts, completed rendering and bundling counts, the per-process Node startup time through dependency imports, and the largest observed post-compilation heap snapshot. The request interval includes worker launch, IPC, compilation and shutdown. These intervals overlap. A shared Markdown partial can require an additional request for managed validation.

## Candidate workloads

Build `benchmarks/LithoSharp.Performance` with `-p:EnableMajorAcceptanceBenchmark=true` and use `Measure-AcceptanceWorkloads.ps1` with a fresh evidence directory. The image codecs are part of Core, so the default project lock applies.

- The `editor` family compares the final versioned inspection with a freshly opened document and measures cancellation of unfinished or deeply nested input. These timings end at `DocumentWorkspace` completion.
- The `yaml` family covers typed binding, small documents, long scalars, deep nesting and unknown metadata. Supply `-PortableAssembly` with the generator’s `netstandard2.0/Syntamark.dll` to compare its values, spans, status and diagnostics with the runtime parser.
- The `site` family measures bound Markdown input and in-memory DocsSite rendering. Body, layout, metadata schema and component edits check parser reuse and fresh output.
- The `images` family measures PNG decoding and encoding, resizing, compositing, public file copying and output cache reuse. The first PNG publication includes creating the resized asset.
- The `factory` family loads a built official site from `-FactoryAssembly` and reads `-FactoryDirectory`. Output and build state stay in the measurement directory. The final sample observes the managed heap after the definition and dependency resolver are released.

The `--mode generator` substage measures the generator’s header scan over Roslyn source text, including reflection. The `--mode agent-ready` workload compares the same 100 linked pages with public Markdown export disabled and enabled. It validates the mirror files and metadata after timing. Use `-DistributionPath` to record package sizes and hashes separately from runtime allocations.

## Native CLI and live preview

Use a published NativeAOT executable and a fresh directory for each corpus. The fixture draws on the Japanese documentation in this checkout. It includes relative links, duplicate leading titles, deep links and technical terms. Run the commands from the repository root with PowerShell, Python 3, Node 24 and the Playwright browsers installed for `tests/fixtures/mdx-browser`.

```powershell
$cli = (Get-Command lithosharp).Source
./eng/New-GuideFixture.ps1 -Root .tmp/guide45
python eng/measure_guide.py $cli .tmp/guide45 --count 15
node tests/fixtures/mdx-browser/measure-preview.mjs $cli .tmp/guide45 15
./eng/New-GuideFixture.ps1 -Root .tmp/guide5000 -Count 5000
& $cli build .tmp/guide5000
node eng/Measure-SectionSearch.mjs .tmp/guide5000/dist
```

Each cold sample starts a new process with no prior output or cache. A second process checks the same site without edits. The timer includes process startup and exit. The harness compares every output hash after both runs, checks the 48 HTML files and reports the executable and tree hashes. To measure separate launches on a busy volume, pass `--interval 1` and report this series separately. The interval precedes the cold timer. It never separates a cold build from its warm build.

The preview samples time a single Markdown save through SSE delivery and the HTTP response. The browser test times a separate series until the changed text is visible in the document. Set `LS_BROWSER=firefox` to repeat it in Firefox. Keep the individual measurements, including the first save. The median limits are 150 ms cold, 20 ms warm and 30 ms for preview.

## Search

Run `node --expose-gc eng/Measure-SearchRuntime.mjs --query-policy core-browser --index dist/search-index.json --query "レイアウト作成" --output <new-report.json>` with Node 24.13.0. The script checks the published client against the source, loads each requested local index chunk, counts bytes, and times a repeat query against the same client. It excludes network and DOM rendering. The default `fixture` policy measures the separate scoped document search helper on its fixed examples or scaled input.

For the generated guide, `node eng/Measure-SectionSearch.mjs dist` checks the expected anchors and the 50,000-byte limit at 5,000 pages.
