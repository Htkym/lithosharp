# Optional proofreading

[日本語](proofreading.ja.md)

Run Yomiyasu explicitly to review Japanese prose in a Markdown document. The CLI uses the Python executable and installed `yomiyasu_lint.py` that you supply. Installing the editor extension, opening a document and building a site do not run the proofreader.

## Review a document

```sh
lithosharp proofread guide.md --python python --yomiyasu /path/to/yomiyasu_lint.py --format json
```

The command reads a UTF-8 file up to 4 MiB. The JSON response identifies the source snapshot, selected segments, parser status, exclusions and findings. Confirm `wasRun` and `state` before interpreting the result. Exit code 0 indicates a completed check. Review the findings even when the command succeeds.

Syntamark selects headings, paragraphs, table cells and link labels. Code, math, image labels, URL destinations and HTML tokens stay outside the prose. Use `--protect System.String` for an identifier that appears outside inline code. Repeat the option for additional identifiers.

## Apply a quick fix

1. Set `lithosharp.pythonExecutable` and `lithosharp.yomiyasuScript` in VS Code.
2. Run **LithoSharp: Restart Language Server**, then **LithoSharp: Proofread with Yomiyasu**.
3. Open Quick Fix on a finding and inspect the suggested text.

The language server converts code-point offsets to UTF-16 positions in the original Markdown. The conversion accounts for the BOM, CRLF line endings, supplementary characters and excluded spans. A replacement needs one exact source range in the unchanged document. A line-only finding, an ambiguous match or a decoded entity may require manual editing.

For a CLI preview, supply `--preview segment:start:length --replacement text`. The segment number and decoded code-point offset are zero-based. This operation reports the original and proposed text without writing to the document.

The JSON report includes `parserStatus`, `hasSyntax` and `isComplete`. A `Partial` result means the parser or source mapping could not cover all the input. A complete document that contains only excluded content returns `NotRun`. Both cases return a nonzero exit code. Check the source before accepting a report with zero findings.

## Export a CI report

```sh
lithosharp proofread guide.md --python python --yomiyasu /path/to/yomiyasu_lint.py --format sarif > proofreading.sarif
```

Keep reports outside the public site. They can contain source paths and excerpts. Read the result in a SARIF viewer and decide which suggestions improve the document.

## Review a replacement with an entity

In `A &amp; B`, the reader sees one ampersand where the source contains five characters. Use the preview to compare the exact original span with the proposed replacement. If the range crosses excluded markup, edit the source manually and run the check again.

## Check a directory or a Git change

Run `lithosharp proofread docs --git-diff main --python python --yomiyasu path/to/yomiyasu_lint.py --format sarif` to check tracked Markdown changes against a Git revision. Omit `--git-diff` to check the directory. The command combines findings in one report. Use a single file for edit previews.

The local `.lithosharp/proofread-cache.json` stores results by source and script SHA-256, profile and protected terms. Keep this cache private.
