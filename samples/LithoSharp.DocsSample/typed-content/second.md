---
title: "Deterministic generated pages"
summary: "Choose a fixed publication time when rendering typed entries."
published_from: "2026-08-15T00:00:00Z"
tags:
  - collections
  - deterministic
environments:
  - Production
---

# Deterministic generated pages

The factory passes a fixed publication time to `ToPages` and appends the returned sources to `DocsSite.Pages`. The same clock value keeps the set of eligible articles stable across builds. To test the boundary, choose a date before this article’s `published_from` value and compare the generated menu.
