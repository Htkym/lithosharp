---
title: 運用と検証
supported_version: "6.0"
---

ローカル生成時の公開 URL は、実際の配信先に合わせます。たとえば `/manual/` で公開する場合は、そのパスを `site.baseUrl` に含めます。

## サイトを公開する

```sh
lithosharp build --emit-deploy-manifest deploy.json
```

CLI は一時出力を検査してから `dist/` を置き換えます。マニフェストには各ファイルのパス、バイト数、コンテンツの種類、SHA-256 のチェックサムが記録されます。`dist/` の内容をアップロードし、マニフェストと `.lithosharp/` の状態ファイルは公開先の外に置きます。

## 現在のサイトを置き換えずに検査する

変更内容を公開前に検査する場合は `lithosharp build --dry-run` を実行します。転送したディレクトリを検査するときは、次のコマンドを使います。

```sh
lithosharp verify-dist -o dist --base-url https://example.org/manual/
```

自分のテストで特定のページを調べる場合は `LithoSharp.Testing` を利用できます。公開先のパスに含まれる URL、見出しへのリンク、各言語のページを検査対象に加えてください。

## 移行後に既存リンクを検査する

検査済みの公開物から[公開 URL の基準](/reference/ja/generated-output-checks/)を作成します。公開候補をアップロードする前にその基準と比較し、ホームページに加えて翻訳した見出しへの直接リンクも確認します。
