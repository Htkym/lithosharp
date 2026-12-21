---
type: Reference
title: Typed site inputs
sources:
  - id: implementation
    resource: site/WebsiteFactory.cs
---
# Typed site inputs

The site factory loads this article as a `GuideSource` and sets its language and public route.
The source field identifies the file that implements the factory.[^implementation]

To trace a published concept, follow its source to the factory and compare the assigned route with the language-specific URL in `llms-index.json`.

[^implementation]: [WebsiteFactory.cs](https://github.com/Htkym/lithosharp/blob/main/site/WebsiteFactory.cs)
