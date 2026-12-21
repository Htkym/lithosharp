# Incremental builds

[日本語](incremental-builds.ja.md)

The CLI keeps private state in `.lithosharp/` under the project by default. Keep it separate from `dist/`. Use the same `--state-dir` for repeated builds of an output. A build refuses to replace files it cannot associate with the selected state.

## Markdown analysis reuse

A local preview holds parsed inputs in memory. Changes to one page can reuse other parsed documents. A title or route change can affect navigation across the site. The preview revalidates the new result before replacing the last successful version.

For a C# project with a generated static manifest and a declared Markdown input root, `serve` compares the files in the compiled catalog with the next set of inputs. Adding or removing a file or changing its YAML `route` triggers compilation. Editing only its body reuses the loaded assembly. If the header exceeds the parser limit, preview reports `LSM013` and keeps the last successful HTML.

For an eligible JSON project, a second identical build can reuse the output after verifying the files. The build checks the recorded paths, sizes and hashes. A newly added unmanaged file needs review. Use a new empty destination if you cannot establish ownership.

## Cacheable renderer example

```sh
lithosharp build MyDocs --format json
lithosharp build MyDocs --format json
```

Compare `cached` and `generatedFiles`. Edit one heading and run the command again. Test a missing file and a changed file separately in a disposable output copy. Never include the state directory in the public upload.

C# factories, API projects, raster cards and MDX can require external work. Avoid assuming a cache hit for those sites. Use [the build stages](build-graph.md) to separate rendering from compilation and restoration.

## Diagnose an unchanged preview

Check the latest diagnostic before clearing state. A failed edit can leave the last valid HTML visible. In WSL, test file notifications on the filesystem holding the sources, especially for a Windows drive mounted at `/mnt/`. Compare a local Linux copy if the editor saves a file but the watcher receives no event.
