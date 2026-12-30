---
title: LithoSharp 6.3 への移行
supported_version: "6.3"
---

CLI とサイトが使用するパッケージをまとめて更新します。以前の公開 URL とアンカーの比較が済むまでは、新しいディレクトリに出力してください。

## バージョン 6.2 から更新する

[6.3 への移行手順](/reference/ja/migration-6.3/)で、.NET 10 のツール、OpenAPI 3.1 の出力、再生成するキャッシュを確認してください。設定済みの `lithosharp.json` は引き続き使えます。

## バージョン 6.1 から更新する

[6.2 への移行手順](/reference/ja/migration-6.2/)に沿ってパッケージを更新します。既存の OKF バンドルから取り込む場合は、[公開するノートの範囲](knowledge.md)を確認してください。

## バージョン 6.0 から更新する

既存の設定のまま `lithosharp build --verify-hashes` を実行します。公開前に[ビルドキャッシュ、配布ファイル、OKF のパスの変更点](/reference/ja/migration-6.1/)を確認してください。

## 5.x から更新する

| 以前の構成 | 6.0 での変更 |
|---|---|
| プロジェクトテンプレート | Markdown サイトは `lithosharp init` で作成します |
| ジェネレーター、アナライザー、コード修正、画像処理の個別パッケージ | `LithoSharp` を参照します |
| `SiteDefinition` または `DocumentationSite` | `ISiteFactory.CreateAsync` から `DocsSite` を返します |
| `/posts/` で始まる公開先 | URL を維持する場合は `routePrefix` に `"posts"` を指定します |
| 検査のためにビルド後に再生成する手順 | `lithosharp build` を 1 回実行します |

各記事の先頭の見出しを確認します。タイトルが未指定の場合は先頭の H1 がタイトルになり、元のアンカーも残ります。タイトルと異なる H1 を本文に残したい場合は `stripLeadingH1` を `false` に設定します。

## 4.x から更新する

SDK と描画処理の変更は [5.0 への移行手順](/reference/ja/migration-5.0/)で確認してください。6.3 では [Syntamark 4.1.0](/reference/ja/syntamark-contracts/) を使います。移行後に見出しの ID と脚注のリンクを確認してください。

## 3.x から更新する

OKF バンドルを使う場合は、検査の前にバージョンを明記します。[ナレッジのガイド](knowledge.md)をご覧ください。

## 2.x 以前から更新する

コレクションを変換する前に、[以前の移行手順](/reference/ja/migration-3.0/)を参照し、YAML の項目名と公開先を確認してください。

## v5 の検査コマンドを置き換える

原稿の検査には `lithosharp build --dry-run` を使います。生成済みのファイルは `lithosharp verify-dist -o dist --base-url https://example.org/manual/` で検査し、URL は実際の公開先に合わせます。[移行手順](/reference/ja/migration-6.0/)ではパッケージ、ファクトリの定義、エディターのプロファイルを確認できます。
