# Performance

[日本語](performance.ja.md)

Measure the exact CLI and project that you intend to deploy. Record the runtime identifier, SDK, command, source and output counts, validation options and machine configuration.

## Build and preview

Measure the first generation in a fresh directory, a second invocation without edits, a single paragraph edit, and a title or route change. Report restore and C# compilation separately. For `serve` measure the time until a request returns the changed content. Include failed and canceled attempts in the record.

## Editor and search

Measure from a versioned change to its accepted diagnostics. Include the document size, open file count and workspace size. For search, record bytes transferred before the first result, subsequent chunk requests and latency for warm and cold queries. Test Japanese terms as well as Latin text.

Verify generated output hashes and checked links before comparing times. See [the build graph](build-graph.md) and [incremental builds](incremental-builds.md).
