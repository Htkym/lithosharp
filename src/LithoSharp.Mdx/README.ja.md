# LithoSharp.Mdx で MDX を描画する

[English](https://github.com/Htkym/lithosharp/blob/main/src/LithoSharp.Mdx/README.md) | 日本語

`DocsSite` で、信頼できる MDX と React を描画するには `MdxRenderer` を使います。通常の Markdown は引き続き Syntamark 4.1.0 で処理します。

```sh
dotnet add package LithoSharp.Mdx --version 6.3.0
lithosharp restore-mdx path/to/worker
```

同じバージョンのパッケージに含まれるワーカーと Node.js 24.13.0 を使ってください。復元時にはワーカーのロックファイルを読み、既定で npm のライフサイクルスクリプトを無効にします。ビルド時には MDX が読み込むモジュールやプラグインのコードが実行されます。

C# ファクトリでは `Renderer = new MdxRenderer(workerDirectory)` と指定します。部分原稿は名前が `_` で始まるファイルかディレクトリに置いてください。描画した見出し、リンク、コンポーネントは Markdown と同じ経路で処理し、見出し単位の検索や Agent Ready と OKF 向けの Markdown への変換に使います。

[MDX の設定](https://github.com/Htkym/lithosharp/blob/main/docs/mdx.ja.md)と[サンプル](https://github.com/Htkym/lithosharp/blob/main/samples/LithoSharp.MdxSample/README.ja.md)をご覧ください。

## MDX が必要なページを選ぶ

通常のガイドは `.md` のままにし、コンポーネントの取り込みや JSX が必要なページを `.mdx` にします。初回配信時は [MDX サンプル](https://github.com/Htkym/lithosharp/blob/main/samples/LithoSharp.MdxSample/README.ja.md)の静的ページとカウンターのあるページを比較し、スクリプトの読み込み後に操作を試してください。

C# から直接 `MdxRenderer` を使う場合は、`await using var renderer = new MdxRenderer(workerDirectory);` と宣言し、ビルドが終わるまで保持してください。`ISiteFactory` で作ったレンダラーを CLI に返すときは、ファクトリを抜ける時点で破棄しないでください。
