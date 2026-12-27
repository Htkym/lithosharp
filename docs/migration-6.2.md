# Upgrade from LithoSharp 6.1 to 6.2

[日本語](migration-6.2.ja.md)

Update LithoSharp.Tool and the LithoSharp packages your project uses to 6.2.0. Use the matching [VS Code extension](language-server.md) 0.8.1. The Markdown parser is Syntamark 4.0.2. Check titled alerts such as `> [!NOTE]+ Limits`. The title now belongs to the alert header.

## Choose what to publish

Existing sites can keep their configuration. To add selected notes, set [`bundles`](open-knowledge-format.md) and review each path filter. Every mount needs a distinct `routePrefix`. Check for collisions with hand-written pages. Include only files that can be public.

The original `DocsSite.FromOpenKnowledgeAsync` overload still includes drafts by default and can publish auxiliary files. To opt into the new publication defaults, pass `new OpenKnowledgePublishOptions()` as the third argument. Recheck logs, sources and backlinks before switching over.

## Check URLs and exported notes

With `"okf": true`, links between concepts now point to relative Markdown files. API references stay on the website. The exported bundle uses `knowledge/index.md`. A site article that would occupy `knowledge/index.html` uses `knowledge/index/`. Markdown mirrors under `knowledge/` or `mirrors/` gain a `mirrors/` prefix. Read the actual paths from `llms-index.json`.

Build into a new directory and compare the results with your previous release. Use your real base URL. Run the last command only if you export OKF.

```sh
lithosharp build docs -o dist-review --verify-hashes
lithosharp verify-dist -o dist-review --base-url https://example.org/docs/
lithosharp okf validate --input dist-review/knowledge --strict-lint
```

The [knowledge network walkthrough](knowledge-network.md) shows how to trace API changes back to notes and check for private content.
