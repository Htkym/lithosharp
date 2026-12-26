# LithoSharp 公式サイトのソース

[English](README.md)

公式サイトは、英日版ハンドブック、リポジトリの文書、実例、ナレッジ記事、API リファレンスを 1 つの `DocsSite` にまとめています。自分のサイトを作成する場合は、[クイックスタート](../docs/quickstart.ja.md)をご覧ください。

## 公式サイトをビルドする

`site/global.json` で指定した SDK、Node.js、PowerShell 7 を用意します。NuGet で 6.1.0 が公開された後は、リポジトリのルートで次のコマンドを実行できます。

```powershell
./site/Build.ps1 -BaseUrl https://htkym.github.io/lithosharp/
```

手元で作成したパッケージを試す場合は、フィードとバージョンを指定します。パッケージの組ごとに、サイトの外にある短いパスを新しい作業ディレクトリとして指定してください。

```powershell
./site/Build.ps1 -LithoSharpVersion 6.1.0 -PackageFeed @('artifacts/packages', 'eng/markdown/feed') -WorkDirectory .tmp/site-work -Output .tmp/site-output -BaseUrl https://htkym.github.io/lithosharp/
```

スクリプトは、サイトとテストの依存関係を個別のロックファイルで復元し、指定した CLI をインストールします。実例のテストに続いて `lithosharp build` を 1 回実行します。ビルド時には掲載するコード例をコンパイルし、一時出力を検査します。ナビゲーション、言語の対応、旧アンカー、API の翻訳、Markdown の出力、配信マニフェストの全項目も検査します。公開は Pages のワークフローが担当します。

## 翻訳を更新する

`content/en` のページと、対応する `content/ja` のページを一緒に編集します。両方の内容を比較し、確認方法を明記した上で `translation-reviews.json` のハッシュを更新します。改行コードは LF に統一してください。

リポジトリ内のガイドは、英日両方の原稿を確認してから `node site/update-documentation-inventory.mjs --write` を実行します。`reference-translation-reviews.json` にファイルのパスとハッシュを記録します。公式サイトは原稿を直接利用します。

`PublicApiDocumentation` は、選択したパッケージとコンパイル済みの実例から公開宣言を取得します。宣言の説明には対応する XML を使います。ビルドすると、対象の英文が作業ディレクトリの `api/english-units.json` に出力されます。新しい項目は `api/ja` で翻訳し、パラメーター名、コード、XML のプレースホルダーを維持します。英語と日本語を照合してから `api/translation-reviews.json` を更新してください。

ビルドは確認記録を読み取るだけです。認証情報、非公開の校正結果、NuGet のキャッシュは、公開用の入力ディレクトリの外に置きます。

## 公開用の Markdown 索引を確認する

生成したサイトの `llms-index.json` を開き、`overview/` と `reference/` の日英両方の項目を探します。ベースパスを考慮して `url` に対応する Markdown ファイルを見つけ、サイズを `bytes` と照合します。見出しを変更する場合は `anchor-aliases.json` に旧フラグメントを残します。
