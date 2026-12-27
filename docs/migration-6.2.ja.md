# LithoSharp 6.1 から 6.2 に更新する

[English](migration-6.2.md)

LithoSharp.Tool とプロジェクトが使う LithoSharp の各パッケージを 6.2.0 に更新します。[VS Code 拡張機能](language-server.ja.md)は 0.8.1 を使います。Markdown パーサーは Syntamark 4.0.2 です。`> [!NOTE]+ Limits` のような記法では、タイトルがアラートの見出しになることを確認してください。

## 公開対象を選ぶ

既存サイトの設定はそのまま使えます。ノートを追加するときは [`bundles`](open-knowledge-format.ja.md) を設定し、パスの指定を確認します。バンドルごとに異なる `routePrefix` を付け、手書きの記事と重複しないか確認してください。外部に公開できるファイルだけを選びます。

従来の `DocsSite.FromOpenKnowledgeAsync` は既定で下書きを含み、補助ファイルも公開します。新しい公開条件を使うには、第 3 引数に `new OpenKnowledgePublishOptions()` を渡します。切り替える前に変更履歴、原資料、参照元のリンクを確認してください。

## 公開 URL と出力したノートを確認する

`"okf": true` のときは、概念同士のリンクに Markdown ファイルへの相対パスを使います。API リファレンスへのリンクはサイトを指します。出力するバンドルの索引は `knowledge/index.md` です。`knowledge/index.html` に該当する記事の公開先は `knowledge/index/` になります。`knowledge/` または `mirrors/` 以下の Markdown ミラーには、先頭に `mirrors/` が付きます。実際のパスは `llms-index.json` で確認できます。

新しいディレクトリに出力し、以前の公開内容と比較します。ベース URL は実際の公開先に合わせます。最後のコマンドは OKF を出力するときだけ実行します。

```sh
lithosharp build docs -o dist-review --verify-hashes
lithosharp verify-dist -o dist-review --base-url https://example.org/docs/
lithosharp okf validate --input dist-review/knowledge --strict-lint
```

[設計ノートと .NET API をつなぐ](knowledge-network.ja.md)では、API の変更から関連ノートをたどる手順と、非公開の原稿が混ざっていないかを調べる方法を説明します。
