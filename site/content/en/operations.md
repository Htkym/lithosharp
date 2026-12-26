---
title: Operations and verification
supported_version: "6.1"
---

Use the same public URL for local generation and deployment. For a project hosted in `/manual/`, include that path in `site.baseUrl`.

## Publish a build

```sh
lithosharp build --emit-deploy-manifest deploy.json
```

The CLI checks the staged output before replacing `dist/`. The manifest lists paths, byte counts, content types and SHA-256 checksums. Upload the files under `dist/`. Keep the manifest and the `.lithosharp/` state directory outside the public root.

## Validate without replacing the current site

Use `lithosharp build --dry-run` for a change you want to inspect before publishing. To inspect an existing directory after transferring it, run the following command.

```sh
lithosharp verify-dist -o dist --base-url https://example.org/manual/
```

Use `LithoSharp.Testing` to make assertions about selected pages in your own tests. Include a URL below the deployment path, a heading link and a page in each supported language.

## Check existing links when upgrading

Capture the [publication baseline](/reference/en/generated-output-checks/) from the verified deployment. Compare the candidate with that baseline before uploading it. Check a direct link to a translated heading as well as the home page.

## Verify a change

A normal build checks paths, sizes and modification times to decide which files it can reuse. Run `lithosharp build --verify-hashes` to check the bytes. Add `--git-diff main` to `proofread` to check only changed Markdown files.

Use `lithosharp test-examples` to run marked examples and tests in child processes. Only run trusted code.
