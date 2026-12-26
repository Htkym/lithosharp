# 日本語を校正する

[English](proofreading.md)

Markdown 原稿の日本語を校正するには、Yomiyasu を明示的に実行します。CLI には、使用する Python の実行ファイルとインストール済みの `yomiyasu_lint.py` を指定します。エディター拡張機能のインストール、原稿を開く操作、サイトのビルドでは校正ツールは起動しません。

## 原稿を確認する

```sh
lithosharp proofread guide.md --python python --yomiyasu /path/to/yomiyasu_lint.py --format json
```

対象は 4 MiB までの UTF-8 ファイルです。JSON の応答には、原稿のスナップショット、対象の区間、解析状態、除外箇所、指摘が含まれます。結果を読む前に `wasRun` と `state` を確認してください。終了コード 0 は検査の完了を示します。コマンドが成功した場合も指摘を確認します。

Syntamark は見出し、段落、表のセル、リンクの表示名を対象にします。コード、数式、画像の代替テキスト、リンク先の URL、HTML トークンは除外します。インラインコードの外にある識別子を除外するときは `--protect System.String` のように指定します。識別子が複数ある場合はオプションを繰り返します。

## クイックフィックスを適用する

1. VS Code で `lithosharp.pythonExecutable` と `lithosharp.yomiyasuScript` を設定します。
2. **LithoSharp: Restart Language Server** を実行し、続いて **LithoSharp: Proofread with Yomiyasu** を選びます。
3. 指摘箇所でクイックフィックスを開き、提案された文章を確認します。

言語サーバーは、コードポイント単位の位置を元の Markdown の UTF-16 位置に変換します。BOM、CRLF、補助文字、除外した区間も考慮します。置換するには、検査時から変更されていない文書で、元の範囲が 1 か所に定まる必要があります。行番号だけの指摘、範囲が曖昧な指摘、文字参照を復号した箇所では、手作業での修正が必要になる場合があります。

CLI で置換内容を確認するには `--preview segment:start:length --replacement text` を指定します。区間の番号と、復号後のコードポイント単位の開始位置は 0 始まりです。この操作は原稿を書き換えず、置換前後の文章を報告します。

JSON レポートの `parserStatus`、`hasSyntax`、`isComplete` を確認してください。`Partial` は、解析や原文の位置の特定が一部で完了しなかったことを示します。解析が完了しても文書全体が校正対象外の場合は `NotRun` になります。いずれも終了コードは 0 以外です。指摘が 0 件でも原稿を確認してください。

## CI 用のレポートを出力する

```sh
lithosharp proofread guide.md --python python --yomiyasu /path/to/yomiyasu_lint.py --format sarif > proofreading.sarif
```

レポートには原稿のパスや抜粋が含まれるため、公開ディレクトリの外に保存してください。SARIF ビューアーで結果を読み、文書に適した提案を選びます。

## 文字参照を含む修正を確認する

`A &amp; B` のアンパサンドは、表示上は 1 文字ですが原文では 5 文字です。修正プレビューで原文の範囲と置換案を比べます。範囲が校正対象外のマークアップをまたぐ場合は、原稿を手で直して再検査します。

## ディレクトリや Git の変更を校正する

`lithosharp proofread docs --git-diff main --python python --yomiyasu path/to/yomiyasu_lint.py --format sarif` で、指定したリビジョンと比べて変更がある Git 管理下の Markdown を校正します。ディレクトリ全体を調べる場合は `--git-diff` を省略します。結果は 1 件のレポートにまとまります。修正案のプレビューには単一ファイルを指定してください。

`.lithosharp/proofread-cache.json` には、原稿とスクリプトの SHA-256、プロファイル、保護語の組み合わせごとに結果を保存します。このファイルは公開しないでください。
