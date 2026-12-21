# LithoSharp 6.0 への移行

[English](migration-6.0.md)

移行前に直近の公開ファイル、公開先 URL、プロジェクトを保存してください。v6 の初回ビルドには新しい出力先を指定します。公開先を維持する必要がある場合は、対象の URL とアンカーを記録します。

## プロジェクトを選ぶ

Markdown サイトは `lithosharp.json` と `content/`、`public/` で構成できます。新しい場所で `lithosharp init MyDocs` を実行して設定ファイルを作り、原稿をコピーしてください。複数の場所からページを作成したりナビゲーションを独自に組み立てたりする場合は、C# プロジェクトを使用します。

| 5.x | 6.0 |
|---|---|
| `LithoSharp.ProjectTemplates` と `lithosharp new` | `lithosharp init` |
| ジェネレーター、アナライザー、コード修正、画像処理の個別パッケージ | `LithoSharp` に統合 |
| `SiteDefinition`、`MarkdownPost`、`DocumentationSite`、`MdxBlogSite` | `DocsSite` と `GuideSource` |
| Markdown 専用サイトでレイアウトに使っていた MDX パッケージ | 組み込みの Docs テンプレート |
| 生成と検査で 2 回行うビルド | `lithosharp build` が一時出力を検査 |
| `check`、`check-output` | `build --dry-run`、`verify-dist` |
| エディター専用の言語サーバー | 同じバージョンの CLI が提供する `lithosharp lsp` |

C# プロジェクトでは `ISiteFactory` に `Task<DocsSite> CreateAsync(SiteFactoryContext context, CancellationToken cancellationToken)` を実装します。[ファクトリの例](cli.ja.md)と[型付き入力のガイド](typed-markdown-collections.ja.md)を参照してください。

## 公開済みの URL を維持する

既定では `content/basics/setup.md` が `basics/setup.html` になります。以前の `/posts/` 配下の URL を維持するには `routePrefix` に `"posts"` を指定します。ディレクトリごとにインデックスを生成するには `urlStyle` に `"clean"` を指定します。例外となるページには公開先を直接指定してください。

相対リンクには原稿のパスを使います。見出しを変更したときは、リンク先を確認します。タイトルを省略した場合は先頭の H1 がタイトルになります。タイトルと異なる先頭の見出しを本文に残すには `stripLeadingH1` を `false` にします。旧アンカーの指定には `{#custom-id}` または `GuideSource.AnchorAliases` を使います。

## 配信内容を確認する

```sh
lithosharp build MyDocs --output candidate --emit-deploy-manifest candidate.json
lithosharp verify-dist --output candidate --base-url https://example.org/manual/
```

URL には設定済みのサブディレクトリも含めます。[移行前の基準と比較](generated-output-checks.ja.md)し、言語の切り替え、検索、[Markdown 出力](agent-ready.ja.md)の公開範囲を確認します。配信マニフェストに記録されたファイルを公開します。`.lithosharp/` は非公開にしてください。

## Markdown の設定と原稿を更新する

LithoSharp 6 は [Syntamark 4.0.1](syntamark-contracts.ja.md) を使います。既定のプロファイルは `syntamark/4` です。エディターのマニフェストや校正コマンドでプロファイルを指定する場合は、`syntamark/4` か `commonmark/0.31.2` を選んでください。古いマニフェストは生成し直します。コンパイラーのプロジェクトでソースパッケージを読み込んでいた場合は、その設定を削除して依存関係を復元してください。

- 同名の見出しや、記号や日本語を含む見出しへのリンクを確認します。アンカーを固定するには `{#setup}` のように指定します。
- 参照リンクの定義と直前の段落の間には空行を入れてください。
- 脚注で `LMD030` または `LMD031` が出た場合は、原稿のラベルを確認します。

ネイティブ版と .NET 版の導入方法は[配布ガイド](distribution.ja.md)で確認できます。

## CI の移行を完了する

CLI と引き続き使うパッケージを 6.0.0 にそろえます。CI で `lithosharp capabilities --format json` を実行し、プロジェクトを復元してロックファイルの差分を確認します。新しい作業場所でビルドし、階層が深いページ、旧見出しへのリンク、検索結果、Markdown 版を比較してから `dist/` を配信します。切り戻しに備えて前の配信内容を保存してください。
