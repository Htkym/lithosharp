# Toolingの機能情報と互換性（schema 1.0）

[English](tooling-capabilities.md)

LithoSharp 6.3.0 の CLI は、プロジェクトを実行せずに、ツールのバージョン、同梱ライブラリ、利用できる機能を報告します。応答のスキーマは `1.0` です。

## 呼び出しと exit code

```sh
lithosharp capabilities --format json
```

標準出力を 1 件の JSON 文書として読みます。終了コードは成功時が 0、処理の失敗が 1、使い方の誤りが 2 です。失敗するとエラー用の応答が返ることがあるため、`capabilities` を読む前に終了コードと `success` を確認してください。

## レポートのフィールド

| field | 型 | 意味 |
| --- | --- | --- |
| `schemaVersion` | string | レポートのスキーマ。現在は `1.0`。メジャーバージョンが一致すれば互換性あり |
| `success` | bool | レポートを生成できたか |
| `exitCode` | int | 0 または 1（レポート生成失敗時） |
| `tool` | identity | 実行中のツール（`LithoSharp.Tool`） |
| `core` | identity | ツールに同梱された Core（`LithoSharp`） |
| `project` | object | プロジェクトの特定結果。`resolved`、`coreVersion`、`reason` |
| `contracts` | array | ツールが認識する契約（name / maturity / schemaVersion / description） |
| `capabilities` | array | 利用できる機能（name / maturity / schemaVersion / description / scope） |
| `error` | string? | 失敗時の説明 |

`tool.version` で起動した CLI を確認します。機能の問い合わせだけでは `project.resolved` は false、`project.coreVersion` は null です。特定のプロジェクトを調べるには、明示的に検査を実行します。原稿と出力の最新の対応は `lithosharp inspect MyDocs --format json` で取得できます。C# プロジェクトを検査するとビルドとファクトリのコードが実行されるので、信頼できるものだけを指定してください。

ディスク上の原稿を自動検出するサイトでは、`buildPlan` が `content.inputRoot` と `content.sourcePath` を各生成物の `path` と `publicPath` に対応付けます。たとえばプレビューでは `content/welcome.md` から `/welcome.html` を特定できます。`projectCoreVersion` はファクトリが参照するライブラリ、または JSON サイトの生成に使うライブラリのバージョンです。キャッシュを再利用したビルドではこの対応表が省略されることがあります。ファクトリが組み立てた仮想ページでは原稿のパスが確定しないため、出力名から推測しないでください。

## Coreのcapability一覧（schema 1.0、すべてStable）

CLI が報告する安定版の機能は次の 10 件です。名前と適用範囲を組み合わせて判定します。

| name | scope | 意味 | capability が無い場合のクライアント動作 |
| --- | --- | --- | --- |
| `document-inspection` | `markdown`, `mdx`, `syntax`, `front-matter`, `project-resolution`, `generated-output`, `runtime` | 未保存文書の検査。`syntax` と `front-matter` はプロジェクトなしで実行でき、残りは明示的なプロジェクト操作を必要とする | 未保存解析を無効化し、ビルド済みの結果のみ表示する |
| `versioned-snapshot` | `syntax`, `project-resolution` | スナップショットが document version と project generation を持ち、古い結果を破棄できる | 古い結果の表示リスクを説明し、自動更新を無効化する |
| `serve-shutdown` | （なし） | stdin 経由の構造化 serve 停止。重複・実行中・起動途中の停止要求は冪等 | 停止は Ctrl+C のみとし、UI にその制約を表示する |
| `source-route-lookup` | `project-resolution` | project / collection / variant の識別を保った source→route 取得。複数候補は複数返す | 拡張子推測を行わず、route 未取得として表示する |
| `mcp-stdio` | `mcp` | ローカルで記事や API を検索します | サーバーを登録しません |
| `openapi-reference` | `api.openapi` | OpenAPI 3.0 と 3.1 の操作とスキーマ、3.1 の Webhook を公開します | OpenAPI の設定を無効にします |
| `translation-verification` | `translation` | 訳文の更新と構造を検査します | 対訳を手動で確認します |
| `api-diff` | `api-diff` | API の変更と影響のある記事を特定します | 差分検査を利用できないことを表示します |
| `test-examples` | `test-examples` | 選択したコード例とテストを実行します | 実行コマンドを無効にします |
| `incremental-stage-cache` | `build` | 未変更の処理結果を再利用します | 通常のビルドを使います |

### Tool 専用の Preview capability

| name | maturity | schemaVersion | scope | 動作 |
| --- | --- | --- | --- | --- |
| `csharp-reference-rename` | `Preview` | `1.0` | `preview-csharp-rename` | 明示した呼び出し側ソースとメタデータに対するRoslynのプレビューです。不完全な範囲は手作業として残し、ファイルには書き込みません。 |
| `proofreading` | `Preview` | `1.0` | `proofread` | 任意のYomiyasuを明示的に実行し、ソースに対応付けた指摘と保護付き編集プレビューを返します。プロジェクトを評価せず、文書に書き込みません。 |
| `open-knowledge-format` | `Preview` | `0.3` | `okf inspect`, `okf validate`, `okf export` | OKF 0.2 と 0.3 のバンドルを検査、検証、エクスポートします。プロジェクトの評価や計算の実行はしません。 |
| `publication-compatibility` | `Preview` | `1.0` | `verify-dist` | 検証済みマニフェストに対して公開URLとアンカーを明示的に比較します。プロジェクト評価や基準の自動昇格はしません。 |
| `preflight-static-inputs` | `Preview` | `1.0` | `markdown`, `mdx` | 明示した入力だけを、プロジェクトを評価せずに検査します。MDXには復元済みの解析用workerが必要です。 |
| `preflight-trusted-catalog` | `Preview` | `1.0` | `trusted-catalog` | 明示的にコンパイルし、信頼するfactoryとcatalogを検査します。描画しません。 |

指定した入力だけを調べるには[静的な事前検査](../src/LithoSharp.Tool/README.ja.md#事前検査)を使います。信頼済みの事前検査では、プロジェクトをコンパイルしてファクトリを実行します。どちらも検査範囲はビルドの一部です。生成したサイト全体を検査するには `build --dry-run` を実行してください。

## 交渉規則

スキーマのメジャーバージョンが一致すれば、新しいマイナーバージョンも受け入れます。未知のフィールド、適用範囲、機能名は読み飛ばします。必須の機能がない場合はその機能を無効にし、理由を表示します。成熟度は文字列で読みます。

エディターでは LSP の初期化応答にある `capabilities.experimental.lithosharp` を確認します。サーバーは `markdownInspection: true`、`mdxInspection: "on-demand-worker"` を返し、事前検査の 2 項目はどちらも `false` です。事前検査は CLI で実行します。

## スナップショットの識別と検証状態

要求と一緒に URI、文書のバージョン、プロジェクトの世代を保持し、古い状態への応答は破棄します。文書を閉じた後は、バージョンを伴わない空の診断一覧が届くことがあります。

[言語サーバー](language-server.ja.md)は、診断と `lithosharp/analysisStatus` に `lithosharpOpenGeneration` と `lithosharpContextGeneration` を付けます。解析状態には `uri`、`version`、`language`、`state`、`message` が含まれます。任意の `projectStatus`、`schemaName`、`schemaScope`、`projectId`、`projectGeneration`、`contextAcquiredAt` は、解析に使った情報を示します。

`ready` は構文を解析できたことを示します。`NoContext` の場合、プロジェクトのルートやスキーマは未確認です。結果が部分的な場合、解析できなかった場合、`LSM013` が出た場合は原稿を調べてください。独自の検証処理、生成物、複数の文書にまたがる確認にはサイトのビルドが必要です。

## 診断と位置の変換契約

CLI の診断は行と列を 1 から数えます。言語サーバーは 0 始まりの UTF-16 座標を使います。位置を変換するときは原文の改行を保ち、補助文字が占める長さを考慮してください。位置がない診断はプロジェクト全体の情報として表示します。Info、Warning、Error はそれぞれ LSP の Information、Warning、Error に対応します。
