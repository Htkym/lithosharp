# サイトの品質検査

[English](site-quality.md)

v6 のビルドは一時出力の各記事を検査してから公開ディレクトリを置き換えます。公開する場合は通常のビルド、変更を検査する場合はドライラン、既存のファイルを検査する場合は `verify-dist` を使います。次の例から目的に合うコマンドを選びます。

```sh
lithosharp build MyDocs --emit-deploy-manifest deploy.json
lithosharp build MyDocs --dry-run
lithosharp verify-dist --output MyDocs/dist --base-url https://example.org/manual/
```

## 原稿の誤りを修正する

相対リンクはリンク元のファイルから解決します。`[インストール](setup.md#install)` の場合、`setup.md` が公開対象で、描画した文書に指定した ID があるか確認します。大文字と小文字、Unicode、明示した ID、見出しの変更に注意してください。原稿が見つからない場合は `LMD003`、公開先のファイルやアンカーがない場合は `LMD005` が報告されます。[診断一覧](diagnostics.ja.md)に対処方法があります。

画像は `public/` にあるか、ファクトリに登録されていることを確認します。サブディレクトリに配信する場合は、リンク先が設定した基準 URL の範囲に収まるようにします。見出しを変えるときは `GuideSource.AnchorAliases` で以前の ID を維持できます。

## リリースを検査する

公開ディレクトリの外にある `deploy.json` を確認します。各項目には出力パス、バイト数、コンテンツの種類、SHA-256 のハッシュが記録されています。転送したファイルと一覧を照合し、状態ディレクトリは非公開にします。HTML、CSS、公開済みの URL との互換性には[既存の出力の検査](generated-output-checks.ja.md)を使います。

実際の公開パス、言語切り替え、メニュー、検索、キーボードのフォーカスはブラウザーで確認します。構造の検査だけでは、スクリプトやスタイル、サーバーのすべての応答を検証できません。公開先の HTTP 検査は別途明示的に実行します。

## 見出しへのリンク切れを直す

ページが存在しても `#install` が見つからない場合は、リンク先の見出し ID を確認します。リンクを直すか、名前を変えた見出しに ID を明示します。再ビルド後に、ベースパスとフラグメントを含めた URL を開きます。[Markdown の見出し](markdown-profiles.ja.md)も参照してください。
