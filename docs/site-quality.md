# Site quality checks

[日本語](site-quality.ja.md)

The v6 build checks the generated articles in staging before replacing the public directory. Use an ordinary build when you want to publish. Use a dry run to validate a change, and `verify-dist` to inspect files that already exist. These commands illustrate the different stages.

```sh
lithosharp build MyDocs --emit-deploy-manifest deploy.json
lithosharp build MyDocs --dry-run
lithosharp verify-dist --output MyDocs/dist --base-url https://example.org/manual/
```

## Fix a source error

A relative Markdown target resolves from the file that contains the link. For `[Install](setup.md#install)`, confirm that `setup.md` is a published article and that the renderer emits the target ID. Check case, Unicode, explicit IDs and renamed sections. A missing source document reports `LMD003`. A missing published target or anchor can report `LMD005`. See [the diagnostic reference](diagnostics.md).

For images, check that the asset is present under `public/` or registered by the factory. A link under a deployment subpath must stay under the configured base URL. Preserve old IDs with `GuideSource.AnchorAliases` when changing headings.

## Check a release

Read `deploy.json` outside the public directory. Each entry records an output path, byte count, content type and SHA-256 digest. Compare the inventory with the transferred files. Keep the state directory private. Use [existing output checks](generated-output-checks.md) for HTML, CSS and publication compatibility.

Include a browser check for the actual subpath, language selector, menu, search and keyboard focus. Structured validation cannot observe every script, stylesheet or server response. Public HTTP inspection is an explicit, separate operation.

## Recover from a broken anchor

If the page exists but `#install` no longer does, inspect the heading ID on the target. Fix the link or assign an explicit ID to the renamed heading. Rebuild, then open the full URL including the base path and fragment. See [Markdown headings](markdown-profiles.md).
