# Performance

[日本語](performance.ja.md)

Measure the exact CLI and project that you intend to deploy. Record the runtime identifier, SDK, command, source and output counts, validation options and machine configuration.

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

For large sites, the current navigation group and pager are static. Other groups load one shared, content-addressed JSON file when opened. Search groups 16 sections per chunk. The index covers the full text even when the result shows a shorter excerpt. Check first-search traffic with `node eng/Measure-SectionSearch.mjs path/to/dist` on the generated Japanese guide fixture.
