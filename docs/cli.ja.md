# CLIとサイトファクトリ

[English](cli.md)

v6 の CLI はディレクトリ、JSON 設定ファイル、C# プロジェクトを受け付けます。ディレクトリに `lithosharp.json` がある場合は、そのファイルを選択します。同じディレクトリの C# ファクトリを使う場合は `.csproj` を直接指定してください。

## 検査と移行

`lithosharp inspect MyDocs --format json` は、選択したサイトを検査して出力パスを報告します。C# プロジェクトを指定すると、そのファクトリをビルドして読み込みます。ソースだけを確認する場合は[静的な事前検査](tooling-capabilities.ja.md)を使います。

v6 より前のプロジェクトは[移行手順](migration-6.0.ja.md)を確認してください。Docusaurus の原稿は `lithosharp migrate docusaurus directory` で調べられます。

## CLIとライブラリで同じ定義を使う

`LithoSharp` を参照するライブラリプロジェクトを作成し、引数なしの公開コンストラクターを持つ `ISiteFactory` の公開具象クラスを 1 つ用意します。この例では既定の `content` と `public` ディレクトリを使います。

```csharp
using System.Threading;
using System.Threading.Tasks;
using LithoSharp;

public sealed class ManualFactory : ISiteFactory
{
    public Task<DocsSite> CreateAsync(SiteFactoryContext context,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new DocsSite
        {
            Site = new() { Title = "Manual", BaseUrl = "https://example.org/manual/" },
            Template = new() { EnableHeaderSearch = true }
        });
    }
}
```

ファクトリが読み込むファイルは `context.ProjectDirectory` を基準にします。`Pages` に原稿を登録すると、登録した一覧が Markdown ファイルの自動検出に代わって使われます。ライブラリから生成する場合は `await site.BuildAsync(projectDirectory, cancellationToken)` を呼び出します。

## コマンド

| コマンド | 結果 |
|---|---|
| `init [directory]` | 設定と最初のページを作成します |
| `build [project]` | 生成物を検査して出力します |
| `build [project] --dry-run` | 出力先を置き換えずに検査します |
| `serve [project] --port 4317` | 開発用プレビューを開始します |
| `verify-dist -o dist --base-url https://example.org/manual/` | ディスクにある既存の出力を検査します |
| `mcp MyDocs/dist` | [MCP と Skills over MCP での検索と引用](agent-ready.ja.md)に使うローカルサーバーを起動します |
| `lsp` | 標準入出力で通信する言語サーバーを起動します |
| `capabilities -f json` | ツールと処理仕様のバージョンを報告します |

`--output` で出力先を、`--state-dir` で非公開の状態を保存するディレクトリを指定します。`--emit-deploy-manifest` は配信ファイルの一覧を出力します。`--dry-run` とは併用できません。C# ビルドは既定で `-c Release` を使います。プロジェクトを復元済みの場合は `--no-restore` を指定できます。ほかのコマンドは `--help` で確認できます。

## 構造化出力と1.xの互換性

ツールから build、inspect、serve を使う場合は `--format json` を指定できます。`schemaVersion`、`success`、`exitCode`、`diagnostics` を確認します。ビルド結果には `generatedFiles`、`siteBasePath`、`cached` も含まれます。コマンドごとの応答は[ツールの対応機能](tooling-capabilities.ja.md)を確認してください。

## 困ったときは

ローカルの文書や見出しが見つからないと、ビルドは停止します。メッセージにある原稿の位置を修正し、再度ビルドします。ディレクトリに複数のプロジェクトがある場合はパスを 1 つ指定します。出力とビルドの状態は別々のディレクトリに保存します。[診断一覧](diagnostics.ja.md)も確認してください。

## 配布方式の制限

通常の Markdown ビルドはネイティブ版 CLI で行えます。C# プロジェクトでは利用者のコードが、MDX では JavaScript が実行されるため、信頼できるプロジェクトだけをビルドしてください。配布前に[インストール手順](distribution.ja.md)を参照してください。

## スクリプトから CLI を呼ぶ

[クイックスタート](quickstart.ja.md)でインストールしたローカルの CLI を、機能の確認からビルドまで使います。

```sh
.tools/lithosharp capabilities --format json
.tools/lithosharp build MyDocs --dry-run --format json
.tools/lithosharp build MyDocs --emit-deploy-manifest deploy.json
```

各コマンドの終了コードを確認してから次へ進みます。ツールのバージョンはインストールした製品を、`schemaVersion` は応答形式を示します。`deploy.json` は `MyDocs/dist/` の外に置き、公開用のビルドが成功したときだけ使います。

## サイトを設定する

`lithosharp.json` に API の入力ファイル、表示順に並べたサイドバーのグループ、言語別のプレフィックスを指定します。ファイルはプロジェクトからの相対パスで指定します。空のプレフィックスは、ほかの言語に属さないページに対応します。

```json
{
  "api": { "openapi": ["spec/store.json"] },
  "sidebar": [
    { "title": "Start", "pages": ["guide.md"] },
    { "title": "API", "prefix": "api", "collapsed": true }
  ],
  "locales": [
    { "code": "en", "label": "English", "prefix": "" },
    { "code": "ja", "label": "日本語", "prefix": "ja/" }
  ],
  "okf": true
}
```

`guide.md` と `ja/guide.md` が両方あるページには、言語切替と `hreflang` リンクが表示されます。

## OpenAPI リファレンスを公開する

OpenAPI 3.0 または 3.1 の JSON ファイルを `api.openapi` に指定します。`Microsoft.AspNetCore.OpenApi` で生成した JSON も使えます。上の設定を使う場合は、次の 3.1 の例を `spec/store.json` に保存してください。Webhook だけを定義する場合は `paths` を省略できます。

```json
{
  "openapi": "3.1.0",
  "info": { "title": "Store", "version": "1.0" },
  "webhooks": {
    "orderCreated": {
      "post": {
        "requestBody": {
          "content": {
            "application/json": {
              "schema": { "$ref": "#/components/schemas/Order" },
              "examples": { "created": { "$ref": "#/components/examples/NewOrder" } }
            }
          }
        },
        "responses": { "204": { "description": "Accepted" } }
      }
    }
  },
  "components": {
    "schemas": {
      "Order": {
        "type": "object",
        "required": ["id"],
        "properties": { "id": { "type": "integer", "examples": [12, 34] } }
      }
    },
    "examples": { "NewOrder": { "value": { "id": 12 } } }
  }
}
```

`lithosharp build MyDocs` を実行します。Webhook のページには `created` の例と、`Order` スキーマへのリンクが表示されます。次の ID は `sharpdeps.symbols`、インラインコード、[MCP のリクエスト](agent-ready.ja.md)で使えます。

| 定義する場所 | ドキュメント ID |
| --- | --- |
| OpenAPI 3.1 の `webhooks.orderCreated` にある `post` | `O:POST webhook:orderCreated` |
| `components.schemas.Order` | `S:Order` |
| `paths["/items"]` に `get` を追加した場合 | `O:GET /items` |

パラメーターやメディアタイプには、単一の `example` か、名前をキーにした `examples` のどちらかを指定します。スキーマの `examples` は配列です。名前付きの例では `value` と `externalValue` のどちらか一方を使います。`externalValue` を指定した場合は、外部のデータを取得せず、アドレスを表示します。

`$ref` には同じ文書内の JSON ポインターを指定してください。別ファイルや外部 URL への参照は、ビルド前に同じ JSON にまとめます。`#/components/schemas/Order` は `S:Order` へのリンクになります。再帰的なスキーマで同じ参照先が再び現れた場合は、参照を残して展開を止めます。

## ドキュメントの変更を検査する

| コマンド | 目的 |
| --- | --- |
| `build MyDocs --verify-hashes` | タイムスタンプが変わらない場合も、入出力のバイト列を検査します。 |
| `build MyDocs --no-build` | MSBuild を起動せず、既存の Release アセンブリと XML コメントを読みます。 |
| `mcp MyDocs --allow-compile` | コンパイラを導入した環境で、信頼できるプロジェクトのコード例をコンパイル検査します。 |
| `translation status MyDocs --format json` | 英日原稿の更新状況と構造を比較します。 |
| `translation record MyDocs` | 確認した原文と訳文の SHA-256 を対にして記録します。 |
| `translation verify MyDocs --strict` | 訳文の更新漏れ、欠落、構造の不一致をエラーにします。 |
| `proofread docs --git-diff main --python python --yomiyasu lint.py` | 変更された Markdown をローカルの Yomiyasu スクリプトで校正します。 |
| `api-diff MyDocs --baseline previous.dll --fail-on-breaking` | 破壊的変更の影響を受ける記事を探します。 |
| `test-examples MyDocs --filter "guide*.md" --timeout-seconds 30` | 信頼できる原稿のうち、実行対象に指定したコード例を検査します。 |

各コマンドの先頭に `lithosharp` を付けます。翻訳検査の既定値は `--source-locale en --target-locale ja` です。言語別のプレフィックスを使わない場合は、`guide.md` と `guide.ja.md` を対にします。記録先を `.lithosharp/translation-reviews.json` から変更するには `--ledger` を指定します。`status` は差分を表示します。CI の合否判定には `verify --strict` を使います。記録がない対訳は構造検査を通過しても `Unreviewed` のままです。訳文を確認してから `record` で現在のハッシュを記録します。原文だけの変更を検出するには、次回以降の CI でもその記録を読み込めるようにしてください。

`LSTR001` は訳文の欠落または確認後の原文だけの変更を、`LSTR002` は見出しの階層や明示 ID の不一致を報告します。どちらも `--strict` でエラーになります。コードフェンスの属性（`LSTR003`）と API シンボル（`LSTR004`）の不一致は常にエラーです。機械処理には `--format json` または `--format sarif` を指定します。
