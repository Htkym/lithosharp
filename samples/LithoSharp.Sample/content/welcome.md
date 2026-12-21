---
title: "Welcome to the LithoSharp Blog Sample"
date: "2026-01-02T09:00:00Z"
summary: "A quick tour of the LithoSharp blog layout."
tags:
  - intro
  - lithosharp
sources:
  - type: feed
    name: LithoSharp Blog
---

## What is LithoSharp

LithoSharp publishes Markdown as a static website. This sample uses the blog listing
and header search. Every post has its own URL, social card and Markdown mirror.

## Write another post

Add a Markdown file under `content/`. Use a first-level heading for its title
and second-level headings for sections. See [Getting started](getting-started.md).

## Preview the blog

Run `lithosharp serve LithoSharp.Sample.csproj` in this sample directory.
Save a post and watch the open page update.

After saving an edit in the preview, run `lithosharp build LithoSharp.Sample.csproj` to publish the updated files to `dist/`.
