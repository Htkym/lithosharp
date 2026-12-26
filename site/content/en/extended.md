---
title: Extended workflows
supported_version: "6.1"
---

Choose an extension according to the content you need to publish.

| Workflow | Starting point |
|---|---|
| C# site | [Docs sample](/samples/en/samples-lithosharp-docssample/) |
| Blog | Set `blog` to `true` and review the [sample](/samples/en/samples-lithosharp-sample/) |
| Interactive React and MDX | [MDX sample](/samples/en/samples-lithosharp-mdxsample/) and [MDX guide](/reference/en/mdx/) |
| Regression tests | [Testing library](/api/en/lithosharp.testing/) |
| Editor | [VS Code and the language server](tooling.md) |

## Enable MDX selectively

Use `LithoSharp.Mdx` for documents that require MDX. The optional renderer uses a Node.js worker. Review the source and dependencies before authorizing restoration or execution. Ordinary Markdown pages use the built-in renderer.

## Test an interactive page

Load the page from its deployed URL and operate a control after the JavaScript loads. Verify that a browser can still read surrounding text when a component fails. The [MDX guide](/reference/en/mdx/) explains worker setup and hydration.
