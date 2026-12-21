---
title: Typed content example
locale: en
status: Published
supported_version: "6.0"
---
# Typed content example

The displayed code is included from the same source file compiled into this site
and its explicitly mapped test project.
It calls [HasPublishedVersion](../../../api/en/M-LithoSharp.Website.Examples.WebsiteExamples.HasPublishedVersion-c2e3a4b41e3d/).

```csharp verify file="../../examples/source/WebsiteExamples.cs"
```

:::component name="version-badge" version="6.0"
:::

For a published page, `HasPublishedVersion(false, "6.0")` returns `true`. Passing `null` as the version returns `false`. A draft can omit the version.
