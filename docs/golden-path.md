# Edit, diagnose and publish a page

[日本語](golden-path.ja.md)

Use this workflow to check the installed CLI and editor with a fresh site. Start with [the quick start](quickstart.md).

## Markdown-only site

Use the two files from the quick start. In `MyDocs/content/welcome.md`, change `setup.md#install` to `setup.md#missing`. Save and run the following command from the parent directory.

```sh
.tools/lithosharp build MyDocs --dry-run --format json
```

Expect `LMD005` at the link. Confirm that `MyDocs/dist/welcome.html` still points to the original heading. Restore `setup.md#install`, run `.tools/lithosharp build MyDocs` and follow the link in the preview.

## MDX site

Use a trusted [MDX example](../samples/LithoSharp.MdxSample/README.md). Restore the worker in an isolated directory. Test an interactive control after deploying under the actual URL prefix.

## Existing project updates

Preserve the published baseline and build into a new directory. Use the [migration guide](migration-6.0.md) for packages and URL settings. Compare the previous addresses with [verification of the candidate](generated-output-checks.md).

## VS Code extension

Open the project directory. Follow a reference and inspect the target heading. Before accepting a rename, review every proposed change. Save and run the build command.

## Multi-root workspace

When several projects share a workspace, confirm the selected project root and the file paths in any edits. Open the project separately if the root is ambiguous.

## Execution boundaries

Installing an extension or opening Markdown does not authorize project code. Use trusted inputs for C# compilation, MDX, dependency restoration and external proofreading.
