---
title: はじめに
supported_version: "6.2"
---

LithoSharp は、Markdown で書いた文書から静的な HTML を生成します。タイトル、言語、公開先の URL は `lithosharp.json` で設定できます。複数のコレクションをまとめたり、ナビゲーションを変更したりする場合は、C# プロジェクトを追加します。

## まずはここから

初めて使う場合は[サイトの作成手順](quickstart.md)を、既存サイトを更新する場合は[移行手順](migration.md)をご覧ください。Markdown で作成するサイトは、Node.js や React を使わずにローカルの CLI でビルドできます。

## 作成できるサイトと主な機能

- [ドキュメント](documentation.md)には、ナビゲーション、目次、サイト内検索を用意できます。
- [型付きコレクション](typed-content.md)では、参照を生成し、フロントマターを検査できます。
- [.NET と OpenAPI のリファレンス](api.md)を、その API を使うガイドと一緒に公開できます。
- [MCP と Skills over MCP](tooling.md) を使うと、AI アシスタントがサイトを検索し、該当する節を引用できます。
- [設計ノートと .NET API をつなぐ](/reference/ja/knowledge-network/)と、仕様変更の影響を受けるノートを探せます。公開条件は [OKF バンドル](knowledge.md)で確認できます。
- [MDX ページ](extended.md)に React コンポーネントを組み込めます。

## 文書の作成から公開まで

原稿に `[準備](quickstart.md)` のような相対リンクを書くと、ビルド時に公開 URL へ変換されます。リンク先の見出しも検査し、検査に通ったファイルを出力します。[機能ガイド](features.md)と[公開手順](operations.md)もご覧ください。

## LithoSharp 6 の構成

CLI は `content/` の Markdown を読み、`dist/` に出力します。ビルドの指定方法は [CLI リファレンス](/reference/ja/cli/)、.NET 10 と 11 での導入方法は[配布ガイド](/reference/ja/distribution/)で確認できます。
