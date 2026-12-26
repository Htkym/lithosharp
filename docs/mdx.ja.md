# MDX とドキュメントサイト

[English](mdx.md)

`LithoSharp.Mdx` は `DocsSite` で使用できる `MdxRenderer` を提供します。通常の文章には Markdown を使い、JSX、React コンポーネント、操作できる実例が必要なページに `.mdx` を使います。

## サイトを作る

`lithosharp init MyDocs` を実行します。MDX をビルドする前に、Node.js 24.13.0 と npm 11.6.2 を用意します。ワーカーのロックファイルでは MDX 3.1.1、React 19.3.1、esbuild 0.28.2 を指定しています。実際に使う CLI またはプロジェクトに対応するワーカーのディレクトリを指定してください。

```sh
lithosharp restore-mdx path/to/worker
lithosharp build MyDocs
```

このディレクトリには `package-lock.json`、`worker.mjs`、`render.mjs` が含まれます。CLI は既定で npm のライフサイクルスクリプトを無効にします。`--allow-scripts` で有効にする前に、パッケージの内容を確認してください。C# のファクトリでは `Renderer = new MdxRenderer(workerDirectory, nodeExecutable)` と指定できます。[サンプルのファクトリ](../samples/LithoSharp.MdxSample/SiteFactory.cs)に例があります。

## Markdown と MDX の解析範囲

通常の Markdown は組み込みのレンダラーで描画します。MDX ワーカーは信頼できる JSX やモジュールをコンパイルします。エディターで構文を検査しても、読み込むすべてのモジュールが正しく実行されるかまでは確認できません。

## コンテンツを書く

`content/tabs.mdx` を作成します。

```mdx
---
title: Example tabs
---
import Tabs from '@theme/Tabs'
import TabItem from '@theme/TabItem'

## Choose a language

<Tabs>
  <TabItem value="en" label="English">Hello</TabItem>
  <TabItem value="ja" label="日本語">こんにちは</TabItem>
</Tabs>
```

プロジェクト内の部品は相対パスで読み込みます。React はロックファイルと同じバージョンを共有します。非公開の実装の読み込みや、独立した複数の React の読み込みを避けてください。

## Docusaurus 互換性

ワーカーには `@theme/Tabs` や `@theme/TabItem` などの互換コンポーネントがあります。レイアウト、キーボード操作、URL の状態を確認します。[Docusaurus の変換レポート](docusaurus-migration.ja.md)で手作業が必要な構文を確認できます。

## Hydration と公開データ

サーバー側で生成した HTML と、ブラウザーに渡すプロパティは公開されます。コンポーネント、読み込み先、プロパティに機密情報を入れないでください。アイランドを使うと、周囲の記事を静的に保ちながら特定のコンポーネントを操作できます。式の内容によってはページ全体の初期化が必要です。

## Docs、検索、拡張

公開先、見出し、ナビゲーション、サイト内検索、API プロジェクトは `DocsSite` に設定します。ワーカーは構造化した本文とブラウザー用のファイルを共通の処理に渡します。公開時には生成された `_mdx/` も配信してください。

## ブラウザーの追加機能

[操作例](../samples/LithoSharp.MdxSample/content/02-interactive.mdx)にカウンターとタブがあります。[選択的な初期化の例](../samples/LithoSharp.MdxSample/content/03-islands.mdx)では、読み込み時、待機時、表示時、メディアクエリーに一致したとき、手動操作による起動を試せます。実際の配信先と同じパスで確認してください。

## 信頼境界と再現性

ビルド前にモジュールと依存関係を確認します。ワーカーとロックファイルは同じリリースのものを使ってください。`LSMDX002` が出た場合は、ワーカーのディレクトリ、依存関係の復元、Node.js の実行ファイルを確認します。コンポーネントやロックファイルを変更したら、ブラウザーでも再度確認してください。

## 描画とブラウザーの動作を分けて調べる

本文が表示されても操作に反応しない場合は、同じビルドのスクリプトを配信し、設定したベースパスから読み込めているかを確認します。[MDX サンプル](../samples/LithoSharp.MdxSample/README.ja.md)の静的ページと対話型ページを比較できます。

## ワーカーを終了する

CLI はプレビューの間、Node.js と esbuild のプロセスを再利用し、終了時に破棄します。プロジェクトのコンポーネントを変更すると、次の描画で変更が反映されます。ブラウザーでは、アセットが変わった場合や MDX の対話部品を含む場合にページを再読み込みします。

C# から直接 `MdxRenderer` を使う場合は、`await using var renderer = new MdxRenderer(workerDirectory);` と宣言し、ビルドが終わるまで保持してください。`ISiteFactory` で作ったレンダラーを CLI に返すときは、ファクトリを抜ける時点で破棄しないでください。
