---
title: Open Knowledge Format
supported_version: "6.2"
---

Open Knowledge Format（OKF）のバンドルでは、概念、出典、メタデータを Markdown で記述します。公開前にローカルのバンドルを検査できます。

## バンドルのバージョンを選ぶ

バンドル直下の `index.md` の YAML ヘッダーに、`okf_version: "0.2"` または `okf_version: "0.3"` を記入します。0.3 では、出典の相対パスを記載した文書の場所から解決します。先頭がスラッシュのパスはバンドルのルートを指します。

## ローカルのバンドルを確認する

```sh
lithosharp okf inspect --input knowledge --format json
lithosharp okf validate --input knowledge --format sarif
```

この検査で確認するのは構造と参照先です。記載内容の根拠は別途確認してください。

## Docs にバンドルを表示する

手元のノートと API リファレンスを一緒に公開するには、`docs/lithosharp.json` に次の設定を加えます。

```json
{
  "bundles": [
    { "path": "../knowledge", "includePaths": ["index.md", "wiki/"] }
  ],
  "api": { "projects": ["../src/Shop/Shop.csproj"] }
}
```

[設計ノートと .NET API をつなぐ](/reference/ja/knowledge-network/)では、サンプルの作成から SharpDeps での参照検査、3 つの MCP サーバーの設定までを試せます。公開する前に[下書きや原資料を除外する条件](/reference/ja/open-knowledge-format/)を確認してください。

[サンプルのバンドル](/knowledge/index.html)には、バージョン 0.2 の英語と日本語の Markdown 原稿が含まれます。サイトのファクトリが各原稿に言語と公開先を指定し、`GuideSource` として登録します。

公開した記事をバンドルとして出力するには、サイトの設定で `okf` を有効にします。`knowledge/` は出力用に空けてください。通常の Markdown ファイルについては[インデックスのガイド](/reference/ja/agent-ready/)をご覧ください。

## バンドルを取得せずに記事を探す

記事の URL、見出し、推定トークン数は `llms-index.json` にあります。[記事取得の例](/reference/ja/agent-ready-metadata/)では見出しを基に Markdown を選びます。OKF バンドルには専用の `index.md` とバージョンがあります。
