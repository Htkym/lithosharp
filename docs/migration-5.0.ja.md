# LithoSharp 5.0 への移行

> これは v5 向けの移行記録です。現行のパッケージ構成とコマンドは [LithoSharp 6 への移行](migration-6.0.ja.md)をご覧ください。

[English](migration-5.0.md)

4.x のサイトと公開済みの出力は残したまま、別の出力ディレクトリで移行を試してください。切り替えを予定している場合は、先に現在のターゲットでビルドし、そのあとで .NET 11 のビルドを別に確認します。公開に成功した時点の出力から取得した基準と、公開 URL やアンカーを比較してください。

## パッケージとツールをそろえて更新する

サイトで使っている LithoSharp のパッケージ参照、CLI、プロジェクトテンプレートをそろえて 5.0.0 に更新してください。プロジェクトファイルがテンプレート由来の `LithoSharpVersion` プロパティを使っている場合は、その値も書き換えます。ロックモードでの復元に切り替える前に、NuGet のロックファイルを更新してください。`.tools` に CLI をインストールしている場合は、公開後に次のコマンドを実行してください。

```sh
dotnet tool update LithoSharp.Tool --version 5.0.0 --tool-path .tools
dotnet new install LithoSharp.ProjectTemplates::5.0.0
```

提供状況は NuGet と Marketplace で確認してください。VS Code 拡張機能は独自のスケジュールで 0.6.0 を対象としています。同梱の言語サーバーは `RollForward=Major` を指定して `net10.0` を対象としているため、.NET 10 が利用可能な環境ではそれを使用し、.NET 11 のみが入った環境でも動作します。ビルドとプレビューのコマンドには、サイトとバージョンをそろえた CLI と、サイトのターゲットに対応する SDK が必要です。[配布とインストール](distribution.ja.md)を参照してください。

## ターゲットフレームワークを選ぶ

| サイトのターゲット | SDK | サイトを実行するランタイム |
| --- | --- | --- |
| `net10.0` | .NET 10 SDK で十分 | .NET 10 |
| `net11.0` | .NET 11 SDK | .NET 11 |

Core、Mdx、Images、Testing は両ターゲットのアセットを提供し、`LithoSharp.Tool` には `tools/net10.0/any` と `tools/net11.0/any` が含まれます。CLI にはインストール先ターゲットに対応する ASP.NET Core 共有フレームワークが必要です。Generators、Analyzers、CodeFixes は Roslyn 4.14.0 を使う `netstandard2.0` のままです。パック済みの Docs テンプレートは .NET 10 SDK だけでビルドできます。LithoSharp リポジトリ本体やドキュメントサイトのビルドには、固定された .NET 11 SDK を使います。

`blog`、`docs`、`empty`、`mdx` のテンプレートには `Framework` パラメーターがあり、既定値は `net10.0` です。CLI のフラグは `--framework`（短縮形 `-f`）です。新しいサイトにはいずれかのコマンドを使ってください。Windows では `.tools/lithosharp.exe` を使います。

```sh
.tools/lithosharp new docs MyDocs -o MyDocs
```

.NET 11 サイトを作成する場合は次の形式を使います。

```sh
.tools/lithosharp new docs MyDocs -o MyDocs --framework net11.0
```

既存のプロジェクトのターゲットを切り替えるには、`TargetFramework` を `net11.0` に設定し、CI で .NET 11 SDK を使うように変更してください。MDX を使う場合は、`bin/Release/net11.0/worker` のような新しいターゲットの出力ディレクトリ配下でワーカーを復元します。生成したサイトは引き続き静的ファイルとして配布します。[MDX の設定](mdx.ja.md)を参照してください。

## Syntamark 3.0.0 のペアを採用する

LithoSharp は公式の Syntamark 3.0.0 ランタイムと対応する `Syntamark.Source` パッケージを固定して使用します。ランタイムは `net10.0` と `net11.0` のアセンブリを提供し、`net11.0` 上の LithoSharp 向け `InternalsVisibleTo` アクセスも維持します。既定の Markdown プロファイルは引き続き `lithosharp-markdown/1` です。

自身のプロジェクトで `Syntamark.Source` を直接コンパイルする場合は、ソース参照を対応する 3.0.0 パッケージへ更新し、C# 14 以降を使用してください。古い言語バージョンを固定しているプロジェクトでは、互換性のある SDK と合わせて C# 14 を選択してください。LithoSharp のジェネレーターとアナライザーは、配布するアセンブリにこのソースをすでにコンパイルして組み込んでいます。[Syntamark 3.0.0 移行ガイド](https://github.com/Htkym/syntamark/blob/v3.0.0/docs/migration-v3.md)を参照してください。

## .NET 11 のハードウェアとランタイムの動作を確認する

- x86 と x64: .NET 11 ランタイムの基準は `x86-64-v2` です。Windows と Linux の ReadyToRun は `x86-64-v3` を対象にします。[最小ハードウェア要件](https://learn.microsoft.com/en-us/dotnet/core/compatibility/jit/11/minimum-hardware-requirements)
- Windows Arm64: Microsoft のランタイム概要では Large System Extensions（LSE）が必須と記載されています。一方で JIT 互換性の個別記事では、Windows Arm64 の最小要件は `armv8.0-a` のままで、LSE を持たないデバイスも含むと説明されています。切り替える前に Microsoft のリリースノートを確認し、対象ハードウェアで動作を確かめてください。[ランタイム概要](https://learn.microsoft.com/en-us/dotnet/core/whats-new/dotnet-11/runtime#updated-minimum-hardware-requirements) / [JIT 互換性の記事](https://learn.microsoft.com/en-us/dotnet/core/compatibility/jit/11/minimum-hardware-requirements)
- URI 解析: .NET 11 の `System.Uri` パーサーは不正な形式の IPv6 URL を拒否します。互換性の検証では、`PublicMarkdownUrlResolver` が .NET 10 で受け入れていた 2 件の URL を拒否し、`GeneratedSiteInspector` が 3 件の不正な入力に対して `LSQ001` を出力しました。`net11.0` のビルドと、.NET 11 へロールフォワードした `net10.0` のビルドで結果は一致しています。絶対 URL に IPv6 ホスト後の区切り文字の欠落、IPv6 リテラルのプレフィックス長、埋め込み IPv4 アドレスの 8 進数セグメントがないかを確認してください。[URI の解析と検証](https://learn.microsoft.com/en-us/dotnet/core/compatibility/networking/11/uri-parsing-validation)
- 開発サーバー: `DevServer` は `WebApplication.CreateSlimBuilder` 経由で Kestrel をホストするため、.NET 11 上で `serve` を実行すると厳格なプロトコル検査に従います。Kestrel は HTTP/2 と HTTP/3 で接続固有の追加ヘッダーを拒否し、`Content-Length` と `Transfer-Encoding` の両方を含むリクエストを処理した後に HTTP/1.1 接続を閉じます。[Kestrel のプロトコル準拠](https://learn.microsoft.com/en-us/aspnet/core/breaking-changes/11/kestrel-strict-protocol-compliance)

.NET 11 SDK では、NuGet の署名検証が有効な場合に `dotnet new install` がダウンロードしたテンプレートパッケージを検証します。ローカルフィードでの検証では、署名なしの 5.0.0 候補が `signatureValidationMode=accept` ではインストールでき、`require` では拒否されました。リポジトリのポリシーでも署名を要求する場合があります。ローカルの `.nupkg` から直接インストールする経路はこのダウンロード検証を通りません。フィードのポリシーと公開パッケージの署名状態を確認してください。[テンプレートパッケージの署名検証](https://learn.microsoft.com/en-us/dotnet/core/compatibility/sdk/11/template-package-signature-verification)

## CLI とビルドの動作を確認する

`net11.0` のプロセス起動経路では `InheritedHandles = []` を設定し、ハンドルの継承を制限します。Windows と Linux では、長期実行する MDX ワーカーとサイトホストに `KillOnParentExit` を適用し、親プロセスが終了すると合わせて終了します。終了処理では標準出力と標準エラー出力の読み出しにキャンセルとタイムアウトを設けており、読み出しがタイムアウトすると末尾の診断出力が途中で切れる場合があります。

ファイル監視キューは同じロックの中でキューのあふれを記録し、監視バリアを受け付けます。監視バリアは受け付け前に記録された取りこぼしを範囲に含みます。キューを正常に停止する際は、受け付け済みの変更を処理し終え、保留中の取りこぼしを報告してから完了します。境界付き TLA+ モデルではこの順序を TLC 1.7.4 で検査します。[形式検証ガイド](formal-verification.ja.md)の手順で `eng/verification/Test-Formal.ps1` を実行してください。

LithoSharp の内部では `System.Threading.Lock`、`GeneratedRegex`、一部の C# 14 と C# 15 の機能を使っています。公開 API は 4.0.0 との互換性を保ち、`union` 型や `closed` 型を公開しません。生成コードは C# 14 や 15 の利用側向けに `@union`、`@closed`、`@with` のように識別子をエスケープします。PNG のエンコードとデコードは、`net10.0` では `ZLibStream`、`net11.0` では `ZLibEncoder` と `ZLibDecoder` を使います。互換性の検証ではテスト対象の画像を 4 つの圧縮レベルすべてで試し、出力バイト列が一致することを確認しました。

## 生成出力を比較する

ドキュメントサイトとサンプルの .NET 10 ビルドと .NET 11 ビルドは、バイト単位で一致する HTML、検索インデックス、画像、その他の静的アセットを出力しました。バイト単位で比較した 6,827 件の生成ファイルのうち、6,826 件が一致しました。これとは別に 3 件のマニフェストはビルドキャッシュのメタデータを除くと一致しました。

違いがあったのは、MDX サンプルの `lithosharp-sw.js` にある 24 桁の 16 進数キャッシュリビジョンキーです。オフラインの Service Worker サポートを有効にすると、`LithoSharp.Mdx` が読み込んだアセンブリのハッシュを計算して古いオフラインキャッシュを無効化します。アセンブリはターゲットごとに異なるため、この値も変わります。キャッシュ対象の 202 件の URL と、スクリプトの残りの部分は一致しました。

4.0 より前から更新する場合は、[OKF バンドルのバージョン要件](open-knowledge-format.ja.md)と [3.0 移行ガイド](migration-3.0.ja.md)も確認してください。
