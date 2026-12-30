# Agent Readyのメタデータと発見用リンク

[English](agent-ready-metadata.md)

生成する一覧には、公開記事と公開用 URL が記録されます。URL には配信先のパスも含まれます。

## メタデータの有効化

公開用のビルドでは先に `site.baseUrl` を設定します。既定では `agentReady` により[記事の Markdown 版](agent-ready.ja.md)と一覧が生成されます。これらを含めない場合は明示的に無効にします。

## 発見用リンクとllms.txt

`llms.txt` にはサイト名と Markdown ファイルへのリンク一覧が含まれます。`llms-full.txt` には記事の本文がまとまっています。特定の記事だけが必要な場合は、`llms-index.json` を取得して個別のファイルを選べます。

## 構造化データの方針

JSON 索引は公開記事ごとの項目を持つ配列です。

| 項目 | 内容 |
|---|---|
| `title` | 記事のタイトル |
| `url` | Markdown の絶対 URL |
| `sourcePath` | 原稿または生成した API ページの論理パス |
| `mirror` | 出力先からの Markdown の相対パス |
| `publicUrl` | 公開 HTML の絶対 URL |
| `apiSymbols` | API ページで定義するシンボル名とアンカーの対応。空の値はページ先頭 |
| `apiParameters` | C# のシグネチャごとにアンカーと引数名の配列を対応付けます |
| `bytes` | UTF-8 のバイト数 |
| `estimatedTokens` | 3 バイトを 1 トークンとして端数を切り上げた概算値 |
| `headings` | 節のレベル、ID、見出しのテキスト |
| `symbols` | 明示的に指定した API 識別子と解決した API 識別子 |

トークン数は目安です。モデルの入力上限を適用するときは、対象のトークナイザーで実際に送る内容を計測してください。

## 独自レイアウト

本文の構造化ノードから索引を生成します。ナビゲーションや共通フッターの文章はページのレイアウトに属します。ガイドの理解に欠かせない内容をコンポーネントで表示する場合は、索引への反映も確認します。

## robots.txtとsitemap

`sitemap.xml` には公開ページの URL が含まれます。独自の `robots.txt` は `public/` に置けます。クローラーの規則とアクセス制御は別々に確認します。公開する索引には公開情報だけを含めます。

## 検証する範囲

公式サイトでは Markdown ファイルの存在、バイト数の一致、索引の節の ID が HTML にあることを検査します。配信時のヘッダーや応答の動作は対象ホストで確認してください。

## 見出しから記事を 1 件取得する

[クイックスタート](quickstart.ja.md)のサイトをビルドしたら、`MyDocs` があるディレクトリで次の Python 3 の例を実行します。「インストール」の節がある記事の Markdown 版の URL とサイズが表示されます。

```python
import json
from pathlib import Path

pages = json.loads(Path("MyDocs/dist/llms-index.json").read_bytes())
for page in pages:
    if any(h["id"] == "インストール" for h in page["headings"]):
        print(page["title"], page["url"], page["bytes"])
```

[OpenAPI の例](cli.ja.md#openapi-リファレンスを公開する)では、`apiSymbols` から `O:POST webhook:orderCreated` や `S:Order` を探すと、API を定義したページが分かります。その API に言及したガイドの `symbols` にも同じ ID が入ることがあります。ID を [`get_api_symbol`](agent-ready.ja.md) に渡すと、定義と関連ガイドをまとめて取得できます。

.NET API を検索する場合は、`symbols` に目的のドキュメント ID が含まれる記事を選びます。独自に生成したリファレンスなどで `symbols` が空の場合は、`title` や `headings` で API 名を探します。配信後に `url` から本文を取得し、HTML 版の該当箇所を示すときは見出し ID を使います。
