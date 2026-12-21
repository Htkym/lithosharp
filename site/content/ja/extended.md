---
title: 追加のワークフロー
supported_version: "6.0"
---

公開したい内容に応じて、必要な機能を選びます。

| 作業 | 参照先 |
|---|---|
| C# サイトを作成する | [Docs サンプル](/samples/ja/samples-lithosharp-docssample/) |
| ブログを作成する | `blog` を `true` にし、[サンプル](/samples/ja/samples-lithosharp-sample/)を確認します |
| React と MDX を組み込む | [MDX サンプル](/samples/ja/samples-lithosharp-mdxsample/)と [MDX ガイド](/reference/ja/mdx/) |
| 回帰テストを作成する | [テスト用ライブラリ](/api/ja/lithosharp.testing/) |
| エディターで原稿を書く | [VS Code と言語サーバー](tooling.md) |

## MDX が必要なページで有効にする

MDX が必要な文書には `LithoSharp.Mdx` を使います。追加のレンダラーは Node.js のワーカーを使用します。依存関係を復元したりワーカーを実行したりする前に、ソースと依存関係を確認してください。通常の Markdown ページは組み込みのレンダラーで描画できます。

## 対話型ページを検査する

配信先の URL を開き、JavaScript の読み込み後に操作します。コンポーネントの実行に失敗した場合も周囲の本文を読めるか確認してください。[MDX ガイド](/reference/ja/mdx/)ではワーカーの設定とハイドレーションを説明します。
