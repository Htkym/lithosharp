# 設計ノートと .NET API をつなぐ

[English](knowledge-network.md)

`OrderStore.SaveAsync` の仕様が変わったとき、どの設計ノートを直せばよいでしょうか。SharpDeps で参照元を探し、LithoSharp でノートと API リファレンスを一緒に公開します。読者はノートからメソッドの定義へ進み、定義から関連するノートに戻れます。

ここでは [knowledge-compiler 1.4.6](https://github.com/GoogleCloudPlatform/knowledge-compiler/tree/v1.4.6)、[SharpDeps 2.3.0](https://github.com/Htkym/sharpdeps)、LithoSharp.Tool 6.3.0 を使います。SharpDeps と LithoSharp は同じファイルを個別に読み込みます。どちらも Syntamark 4.1.0 を使い、OKF の脚注を出典 ID と照合します。手元にある [OKF 0.3 バンドル](open-knowledge-format.ja.md)も使えます。

## 作業ディレクトリを用意する

信頼できるリポジトリで .NET 11 SDK、Python 3.10 以降、PyYAML 6 を用意します。knowledge-compiler はリポジトリの外に置き、取得先の絶対パスを環境変数 `KC` に設定します。以降のコマンドはリポジトリのルートで実行してください。

```sh
dotnet tool install --global SharpDeps --version 2.3.0
dotnet tool install --global LithoSharp.Tool --version 6.3.0
```

空のディレクトリで試す場合はソリューションを作り、[サンプルのノート一式](https://github.com/GoogleCloudPlatform/knowledge-compiler/tree/v1.4.6/examples/starter-vault)をコピーします。既存のノートを使う場合はコピーを省きます。

```sh
dotnet new sln -n Shop --format slnx
dotnet new classlib -o src/Shop -f net11.0
dotnet sln Shop.slnx add src/Shop/Shop.csproj
cp -R "$KC/examples/starter-vault" knowledge
mkdir docs
```

次のコードを `src/Shop/Orders.cs` に保存します。

```csharp
using System.Threading.Tasks;

namespace Shop;

public interface IOrderStore
{
    Task SaveAsync();
}

public sealed class OrderStore : IOrderStore
{
    public Task SaveAsync() => Task.CompletedTask;
}
```

原資料は `knowledge/raw/` に置きます。生成先の `docs/dist/` はバージョン管理や追加の文書検査から除外します。

| パス | 用途 |
| --- | --- |
| `Shop.slnx`、`src/Shop/Shop.csproj` | コード解析に使うソリューションと API リファレンスの生成元 |
| `knowledge/index.md` | `okf_version: "0.3"` を宣言するバンドルのルート |
| `knowledge/wiki/` | この例で公開するノート |
| `knowledge/raw/`、`knowledge/log.md` | 原資料と変更履歴 |
| `docs/lithosharp.json`、任意の `docs/content/` | サイト設定と手書きのガイド |

## ノートとコードを結び付ける

knowledge-compiler で資料を取り込むか、セッションの内容をノートにまとめます。普段のノートでは `IOrderStore` や `OrderStore.SaveAsync` をバッククォートで囲みます。ノート同士は `[保存方法](Storage%20policy.md#retention)` のような Markdown リンクで結びます。ファイル名と見出しは実際の参照先に合わせてください。

CI で参照先の存在を確認したいときは、ノート冒頭の YAML に `sharpdeps.symbols` を追加します。手元のコピーから公開用のノートを 1 件選び、既存の OKF 項目を残して追記してください。

```yaml
sharpdeps:
  symbols: [Shop.IOrderStore, OrderStore.SaveAsync]
```

明示したシンボルが改名などで見つからなくなると、`check-docs` は `unresolved_symbol` を報告します。本文中のインラインコードは候補として扱います。同名の候補がある場合は完全修飾名を使い、オーバーロードを区別するときはドキュメント ID を指定します。`design/adr/storage.md` などリポジトリ内の通常文書では、`[Orders.cs](../../src/Shop/Orders.cs)` と書けばファイルの移動も検出できます。OKF ノートからバンドル外のコードを参照するときはシンボルを使います。バンドルの外に出るリンクは OKF の厳格検査に通りません。

## 選んだノートを公開する

次の設定を `docs/lithosharp.json` に保存します。相対パスの基準はこのファイルの場所です。`baseUrl` は実際の公開先に合わせてください。

```json
{
  "$schema": "https://raw.githubusercontent.com/Htkym/lithosharp/main/schemas/lithosharp.schema.json",
  "site": {
    "title": "Shop Architecture & API",
    "baseUrl": "https://example.org/docs/",
    "language": "ja",
    "timeZone": "Asia/Tokyo"
  },
  "api": { "projects": ["../src/Shop/Shop.csproj"] },
  "bundles": [{
    "path": "../knowledge",
    "routePrefix": "knowledge",
    "includePaths": ["index.md", "wiki/"],
    "includeDrafts": false
  }]
}
```

## CI で検査する

復元や解析でプロジェクトのビルド処理が動くため、信頼できるリポジトリで実行します。次の例では POSIX シェルを使い、文書検査のコマンドが成功したときも結果に指摘がないか確認します。

```sh
set -eu
python "$KC/scripts/vault_lint.py" knowledge --strict
dotnet restore Shop.slnx
sharpdeps sync --trusted --require-complete
sharpdeps check-docs --json > check-docs.json
python -c 'import json,sys; r=json.load(open("check-docs.json",encoding="utf-8-sig")); print(r["text"]); sys.exit(r["truncated"] or not r["text"].strip().endswith("issues: 0"))'
lithosharp okf validate --input knowledge --strict-lint
lithosharp build docs
lithosharp verify-dist -o docs/dist --base-url https://example.org/docs/
```

`issues: 0`、`Completed`、`Conformant` を確認します。`[^design-brief]` のような脚注は、`sources[].id` の同じ ID を参照できます。対応する定義がなければ `LMD031` が出ます。SharpDeps が `Partial` を返したら、`sharpdeps sync --trusted --require-complete --json` の `indexDiagnostic.causes` で理由を確認してください。たとえば `markdown.link-target-resolution-pending` は、文書リンクの解決が保留になっていることを示します。

静的サーバーで `docs/dist/knowledge/` のノートを開きます。**関連 API リファレンス**からメソッドに進み、**関連ガイド**から元のノートに戻れることを確認します。英語の表示は **Related APIs** と **Conceptual Guides** です。`docs/dist/llms-index.json` でノートの `symbols` も確認してください。

コードを変更したら `sharpdeps relations --impact --git-diff HEAD --json` を実行します。直接言及しているノートには `mentions_symbol` が付きます。関連ノートを調べるには `inspect` や `relations` で `links_doc` をたどります。影響分析は文書同士のリンクを自動ではたどりません。以前のアセンブリがあれば `lithosharp api-diff docs --baseline previous/Shop.dll --fail-on-breaking` で破壊的変更を調べられます。

## 読者に見える内容を確認する

[公開条件](open-knowledge-format.ja.md)と公開対象の本文を確認します。除外したファイルへのリンクも、ラベルは読者に見える場合があります。公開ノートの本文、リンクのラベルや参照先、出典名に機密情報を書かないでください。

配信前に、非公開のテスト資料にだけ含まれる目印を `docs/dist/` 全体で検索します。HTML、Markdown、検索データ、`llms.txt`、`llms-full.txt`、`llms-index.json` が対象です。ファイル一覧に下書き、変更履歴、添付ファイルがないことも確認します。例えばテスト資料に `PRIVATE_TEST_MARKER` と記入してビルドし、ripgrep で `rg -uuu -F 'PRIVATE_TEST_MARKER' docs/dist` を実行します。一致が 0 件で、読み取りエラーがないことを確認してください。

## VS Code で 3 つのサーバーに問い合わせる

次の設定を `.vscode/mcp.json` に保存します。`<kc-plugin-dir>` は knowledge-compiler を取得したディレクトリの絶対パスに置き換えます。必要なパッケージを導入した Python を使ってください。同期とビルドが終わってからサーバーを起動します。`--trusted` を指定するのは信頼できる作業ディレクトリだけです。

```json
{
  "servers": {
    "knowledge-compiler": {
      "type": "stdio",
      "command": "python",
      "args": ["<kc-plugin-dir>/scripts/mcp_stdio.py"],
      "env": { "KC_VAULT_PATH": "${workspaceFolder}/knowledge" }
    },
    "sharpdeps": {
      "type": "stdio",
      "command": "sharpdeps",
      "args": ["mcp", "--root", "${workspaceFolder}", "--trusted"]
    },
    "lithosharp": {
      "type": "stdio",
      "command": "lithosharp",
      "args": ["mcp", "${workspaceFolder}/docs/dist"]
    }
  }
}
```

設計の根拠は `kc_query_vault` で探し、元のノートは `kc_read_note` で読みます。コードとの対応は SharpDeps の `check_docs` と `relations` で確認します。LithoSharp の `get_api_symbol` に `{"symbol":"M:Shop.OrderStore.SaveAsync"}` を渡すと、公開された宣言と関連ガイドを取得できます。ノートのサーバーは非公開資料も読み取れます。バンドル全体の閲覧を認めたクライアントだけに接続してください。
