# Performance

[日本語](performance.ja.md)

Measure the exact CLI and project that you intend to deploy. Record the runtime identifier, SDK, command, source and output counts, validation options and machine configuration.

## What changed in 6.1

Rebuilding after a single edit, rechecking C# examples and refreshing MDX previews took less time in 6.1. Budget more time and disk space for the first build of a large site.

| Workload | 6.0.0 median (ms) | 6.1.0 candidate median (ms) |
| --- | ---: | ---: |
| Linux, 45 Japanese articles, first build | 45.85 | 28.95 |
| Linux, 45 articles, unchanged | 10.57 | 8.86 |
| Windows, 1,000 articles, first build | 6,277 | 7,713 |
| Windows, 1,000 articles, one body edit | 5,989 | 1,223 |
| Linux, 5,000 articles, first build | 3,178 | 5,116 |
| Linux, 5,000 articles, one body edit | 4,490 | 1,658 |
| Windows, API project, change all 50 verified C# examples | 1,841 | 564 |
| Windows, MDX preview, second and third saves | 7,032 | 501 |

The comparison alternated Release NativeAOT builds of `4649591` and `d6375d1` on an Intel Core Ultra 7 258V with 32 GB RAM. Windows used ReFS. Linux used Ubuntu 26.04 on WSL 2 with ext4. The 45-article test used 21 pairs with at least 80% CPU idle before each pair. The other rows used five pairs. The API and MDX tests set `DOTNET_PROCESSOR_COUNT=4`. Each CLI build includes process startup and exit. MDX timing ends when the preview serves the updated HTML.

For each version, the article builds matched the paths and SHA-256 digests of a separate clean build. On the fixed 5,000-article input, `.lithosharp/` grew from 3.95 MB to 224.45 MB and `dist/` grew from 166.71 MB to 210.20 MB. The number of search section files fell from 6,318 to 1,580. The largest first search across the three queries below transferred 34,867 bytes in 6.1. These figures depend on the inputs.

For `lithosharp mcp` against a built 45-article site, the median from process creation to the first `tools/list` response was 8.91 ms on Linux and 18.69 ms on Windows with low load before each pair. Windows medians rose to 21.54 ms for back-to-back launches and 28.85 ms with `CREATE_NO_WINDOW`. Each series used 21 launches.

## Measurements for LithoSharp 6.0.0

The table uses the NativeAOT CLI built from [f48e670](https://github.com/Htkym/lithosharp/commit/f48e670f7edd5a11e10fd411925fa4bd3a4cfe9b) with Syntamark 4.0.1. The test site contained 45 Japanese Markdown articles (397,135 bytes) and produced 150 files. A first build includes generation and validation. An unchanged build still checks all published files. Both timings include process startup and exit.

| Platform and operation | Runs | Median (ms) | p95 (ms) | Over budget |
|---|---:|---:|---:|---:|
| Windows x64, first build | 21 | 63.61 | 79.49 | 0 over 150 ms |
| Windows x64, unchanged | 21 | 17.90 | 20.16 | 2 over 20 ms |
| Windows x64, repeated unchanged | 47 | 17.20 | 18.16 | 0 over 20 ms |
| Linux x64, first build | 15 | 53.59 | 134.98 | 0 over 150 ms |
| Linux x64, unchanged | 15 | 11.14 | 14.35 | 0 over 20 ms |
| Windows, save to Chromium update | 15 | 13.04 | 30.38 | 1 over 30 ms |
| Windows, save to Firefox update | 15 | 23.02 | 47.32 | 4 over 30 ms |

The host had an Intel Core Ultra 7 258V and 32 GB RAM. Windows used ReFS and PowerShell `ProcessStartInfo` to run `lithosharp build .`. The Windows CLI comparison alternated the previous and new binaries. The low-load run required at least 80% idle CPU over the preceding second before each first build or repeated pair. In a separate run at 48.82% mean idle CPU, the unchanged median was 18.56 ms and p95 was 22.25 ms. Six of 21 calls exceeded 20 ms. Linux used Ubuntu 26.04 on WSL 2 with ext4. These figures describe this workload and hardware.

The first search transferred at most 24,933 bytes with 5,000 guides and 43,076 bytes with 5,000 guides plus 301 API pages, including the search script. The three queries were `レイアウト作成`, `ＣＳＶ登録` and `C# .NET @page --filter-class`. On a 51,200-unit UTF-16 document, 400 editor changes took a median 0.446 ms and a maximum 2.640 ms to return diagnostics. A separate 175,447-unit design document took 1.553 ms at the median and 6.577 ms at p95 over 31 changes.

## Build and preview

Measure the first generation in a fresh directory, a second invocation without edits, a single paragraph edit, and a title or route change. Report restore and C# compilation separately. For `serve` measure the time until a request returns the changed content. Include failed and canceled attempts in the record.

## Editor and search

Measure from a versioned change to its accepted diagnostics. Include the document size, open file count and workspace size. For search, record bytes transferred before the first result, subsequent chunk requests and latency for warm and cold queries. Test Japanese terms as well as Latin text.

Verify generated output hashes and checked links before comparing times. See [the build graph](build-graph.md) and [incremental builds](incremental-builds.md).

## Measure a 6.1 build

Use the Release build of `benchmarks/LithoSharp.Performance` with `--size 5000 --scenario all`. The `--profile docs-api-verify` workload includes a project and 50 verified fences. Compare the file count and SHA-256 before comparing times. Run a clean build, an unchanged build and a single article edit separately.

For large sites, the current navigation group and pager are static. Other groups load one shared, content-addressed JSON file when opened. Search groups 16 sections per chunk. The index covers the full text. Above 100 pages, each result excerpt is limited to 84 UTF-16 code units, down from 180. The excerpt ends on a text element boundary. Check first-search traffic with `node eng/Measure-SectionSearch.mjs path/to/dist` on the generated Japanese guide fixture.
