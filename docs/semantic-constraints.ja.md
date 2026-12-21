# 文書の意味制約

[English](semantic-constraints.md)

フィールドごとの要件には型付きヘッダーを使い、複数の文書を照合する規則はファクトリで検査します。

## 条件に応じて項目を必須にする

[公式サイトのモデル](../site/WebsiteModels.cs)では、`SupportedVersion` に `ContentRequiredWhen("status", "Published")` を指定しています。公開対象の記事には対応バージョンが必要です。公開しない下書きでは省略できます。

```yaml
title: 準備
locale: ja
status: Published
supported_version: "6.0"
```

モデルを[生成対象のコレクション](source-generators.ja.md)に含め、公開と下書きの両方をテストします。ヘッダーを変換できなかった場合は、ローダーの診断を報告し、コレクションを使う前に処理を停止します。

## 記事同士の関係を検査する

ファクトリでは、対象の原稿をすべて読み込んだ後で言語ごとの ID や必要な翻訳を照合できます。実際の公開範囲を対象にしてください。公式サイトは[入力検査スクリプト](../site/validate-coverage.mjs)で英日原稿の組とバイト列のハッシュを確認します。

エディターは取得済みのスナップショットから項目やリンクの問題を報告できます。編集が成功しても、すべての文書に対するファクトリの検査は完了していません。`lithosharp build --dry-run` で候補を検査します。

## 下書きを公開するときの検査

下書きの検査用原稿では `supported_version` を省きます。`status` だけを `Published` に変え、必須項目の不足が報告されることを確認します。`supported_version: "6.0"` を加えて再ビルドすれば、条件付きの検証と翻訳やルートのエラーを切り分けられます。
