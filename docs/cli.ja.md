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
