# LithoSharp.MdxSample

[English](https://github.com/Htkym/lithosharp/blob/main/samples/LithoSharp.MdxSample/README.md) | 日本語

静的な MDX ページと操作できる MDX ページを 1 つの `DocsSite` で生成します。リポジトリ指定の SDK、.NET 10 ランタイム、Node.js 24.13.0 を用意してください。次の手順ではリポジトリ内のコードを実行します。

```sh
npm ci --prefix src/LithoSharp.Mdx/worker --ignore-scripts --no-audit --no-fund
cd samples/LithoSharp.MdxSample
dotnet run -c Release -f net10.0
```

[ファクトリ](SiteFactory.cs) でリポジトリ内のワーカーを選び、`/guide/` 以下に拡張子のない URL を生成します。LithoSharp 6.0.0 でプレビューする場合は、サンプルのディレクトリで次のコマンドを実行します。

```sh
lithosharp build LithoSharp.MdxSample.csproj
lithosharp serve LithoSharp.MdxSample.csproj
```

モジュールの読み込み、対話型コンポーネント、静的な代替表示、ワーカーの設定については [MDX のガイド](https://github.com/Htkym/lithosharp/blob/main/docs/mdx.ja.md)をご覧ください。
