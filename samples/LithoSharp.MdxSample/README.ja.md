# MDX と React を使ったサイトの例

[English](https://github.com/Htkym/lithosharp/blob/main/samples/LithoSharp.MdxSample/README.md) | 日本語

静的な MDX ページと操作できる MDX ページを 1 つの `DocsSite` で生成します。リポジトリ指定の SDK、.NET 10 ランタイム、Node.js 24.13.0 を用意してください。次の手順ではリポジトリ内のコードを実行します。

```sh
npm ci --prefix src/LithoSharp.Mdx/worker --ignore-scripts --no-audit --no-fund
cd samples/LithoSharp.MdxSample
dotnet run -c Release -f net10.0
```

[ファクトリ](SiteFactory.cs) はサンプル内の `content/` を読み、同じディレクトリの `dist/` に出力します。リポジトリ直下から `dotnet run --project samples/LithoSharp.MdxSample -c Release` を実行しても入出力先は同じです。`/guide/static/` から、ページ全体を操作できる例と、一部の部品だけを操作できる例に移動できます。LithoSharp 6.3.0 でプレビューする場合は、サンプルのディレクトリで次のコマンドを実行します。

```sh
lithosharp build LithoSharp.MdxSample.csproj
lithosharp serve LithoSharp.MdxSample.csproj
```

## ブラウザー向けの追加サンプル

`dotnet run -c Release -- --browser-demo` を実行すると、`/sub/` 配下で公開する次の例も生成します。既定のサイトでは Service Worker と閲覧数の計測を使いません。

| 出力先 | 動作 |
| --- | --- |
| `.artifacts/plain` | サブパス配下で共通ナビゲーションと MDX の操作を使う |
| `.artifacts/current` | オフラインで閲覧でき、ボタンで閲覧数の計測に同意できる |
| `.artifacts/next` | 読者がボタンを押してオフライン版を更新できる |
| `.artifacts/retired` | このサイトのキャッシュを削除し、Service Worker の登録を解除する |

[追加サンプル](BrowserDemo.cs) は、仮出力したファイルからキャッシュ対象の一覧を作ります。更新を試すには、HTTPS または localhost の同じ URL で公開する内容を順に切り替えてください。計測に同意している間だけ、閲覧したページのパスを `/sub/metrics` に送ります。ブラウザーテストではこのリクエストを捕捉します。静的ファイルの配信だけでは集計できません。

ブラウザーテストの依存パッケージと Playwright の Chromium、Firefox を用意し、リポジトリ直下の PowerShell で `./eng/Test-MdxBrowser.ps1` を実行します。テストは Release ビルドを使い、厳格なコンテンツセキュリティポリシーの下で静的ページと画面遷移を検証します。編集可能なコード例では、隔離したフレーム内で入力した JavaScript を実行するため、別の配信環境で検証します。

モジュールの読み込み、対話型コンポーネント、静的な代替表示、ワーカーの設定については [MDX のガイド](https://github.com/Htkym/lithosharp/blob/main/docs/mdx.ja.md)をご覧ください。

## 操作できるページを試す

`/guide/interactive/` を開き、カウンターを 3 から 4 に進め、言語タブを切り替えます。切り替え後のクエリ文字列を残してページを再読み込みし、生成済みの本文とブラウザー側の処理を確認します。
