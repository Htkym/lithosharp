# Changelog

## 0.8.1

Use this version with LithoSharp.Tool 6.2.0. The bundled language server uses Syntamark 4.0.2 to recognize titled alerts without reporting the marker as a link.

## 0.8.0

Use this version with LithoSharp.Tool 6.1.0.

- Register the local MCP server when the workspace is trusted and a project has been detected.
- Run **LithoSharp: Copy MCP Server Configuration** to use the same project in another MCP client.
- Keep snippet compilation disabled by default. Clients that support Skills over MCP can load the bundled `lithosharp-query` instructions.
- Prioritize open documents and their links during language server startup.

## 0.7.0

Use this version with LithoSharp.Tool 6.0.0. See [workspace migration](README.md#upgrade-an-existing-workspace-to-v6) for the CLI path and a link diagnostic check.

- Start `lithosharp lsp` from the selected CLI and discover `lithosharp.json` sites.
- Send incremental changes immediately and refresh diagnostics for links to changed headings.
- Use the Syntamark 4 documentation profile and report unresolved footnotes at the original label.
- Apply F2 renames through the same version-checked confirmation as the dedicated command.
- Offer Quick Fix for uniquely mapped Yomiyasu findings on request.

## 0.6.0

- Bundle the LithoSharp 5.0.0 language server for .NET 10. It also starts on .NET 11 when .NET 10 is absent.
- Support the matching LithoSharp.Tool package on .NET 10 and .NET 11.

## 0.5.0

- Target the bundled 3.1.0 language server and matching site Tool, using Syntamark 2.0.0.
- Add acquired-schema Markdown completion and static validation, scoped definition/reference navigation, and guarded Markdown rename previews and application. Typing does not run constructors, validators or site factories; incomplete evidence remains unverified.
- Provide explicit rename and move previews. Use `LithoSharp: Rename Markdown References` for guarded text edits; ordinary F2 cannot retain the server's version guard, and Explorer moves do not automatically rewrite references. C#, generated C# and dynamic MDX remain separate review scopes.
- Withdraw stale project evidence on detected input changes and keep unsaved project inputs from acquiring disk-based context. Save inputs and rerun Inspect or Build to refresh; unmonitored inputs are not guaranteed current.
- Pass the configured Node executable to MDX preflight and cancel superseded capability probes with their owned processes. Markdown-only diagnostics do not require Node.js; MDX analysis requires an explicit worker restore. Preview remains limited to saved, built output.

## 0.4.0

- Show separate document-analysis, project-context, schema-scope and explicit-operation states. Unavailable or custom build-only checks stay unverified.
- Validate CLI schema versions, required fields, diagnostic locations and exit-code agreement before reporting a successful build or output check.
- Invalidate saved context and results when project selection or observed inputs change; reject late results from earlier generations.
- Link diagnostics to the official English/Japanese reference without changing their locations or inventing source ranges.
- Bundle the matching 2.2.0 language server. Optional context fields remain compatible with older protocol consumers. Check the Marketplace for publication status.

## 0.3.0

- Use Markdown section hierarchy and subtree ranges for Outline symbols while retaining original heading navigation positions. MDX keeps its separate heading path.
- Report unavailable Markdown analysis separately when no reliable source range exists, and discard stale document/context results.
- Document project-context boundaries, compiler-only custom schema checks, analysis limits and the typed-content walkthrough in English and Japanese.
- Bundle the current language server with the verified Syntamark 1.2.0 pair. Core packages use their separate 2.1.3 release channel.

## 0.2.0 — 2026-10-18

- Display the extension as **LithoSharp for VS Code** and use the shared LithoSharp icon.
- Rewrite the English and Japanese guides around installation, commands, settings, requirements and troubleshooting.
- Keep the extension identity `htkym.lithosharp` and the existing runtime behavior.

## 0.1.0 — 2026-10-07

- Add project selection, workspace trust, CLI build and server commands, Markdown/MDX diagnostics, heading navigation and saved-site preview.
- Bundle the .NET language server and locked MDX worker source. Markdown diagnostics do not require Node.js; MDX analysis requires an explicit worker restore.
