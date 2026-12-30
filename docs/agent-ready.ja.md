# Agent Readyの公開Markdown

[English](agent-ready.md)

AI アシスタントから手元のサイトを検索するには、[MCP と Skills over MCP](#mcp-でローカルサイトを検索する) を使います。HTTP で記事を取得する場合は、既定で出力される記事ごとの Markdown、一覧、JSON 索引を利用できます。配信前に Markdown 版の内容を確認してください。

## 機能の有効化

ルート設定の `agentReady` は既定で `true` です。`"agentReady": false` にすると、記事の Markdown 版、`llms.txt`、`llms-full.txt`、`llms-index.json` の出力を省けます。C# サイトでは `DocsSite.AgentReady` を使います。[ナレッジの出力](open-knowledge-format.ja.md)は別の `okf` 設定で指定します。

## Markdownの提供と索引への掲載

Markdown 版の対象は公開された記事です。記事の生成対象から除外した下書きには公開ページもありません。`public/` に直接置くファイルは、別途公開される入力です。非公開の資料はこのディレクトリの外に置きます。

## ルートと原文と公開メタデータ

| 記事の出力 | Markdown の出力 |
|---|---|
| `manual/setup.html` | `manual/setup.md` |
| `manual/setup/index.html` | `manual/setup/index.md` |

HTML の出力中に本文の内容を収集して、読み取り用の Markdown を作ります。原稿の文字列、フロントマターの全項目、ブラウザーの動作がそのまま再現されるわけではありません。[メタデータの形式](agent-ready-metadata.ja.md)も参照してください。

## 型付きレンダラーと完全なprovider

C# のファクトリでは、返す `GuideSource` を選択できます。一覧ページやメニュー、要約を作成する前に公開条件を確認します。コンポーネントが表示する値も Markdown 版に含まれる場合があります。

## 静的MDXと明示的provider

MDX ワーカーは構造化した本文を返します。操作例やコードのテキストを確認し、非公開にする情報が含まれていないことを確かめます。ページのプロパティに機密情報を入れないでください。

## 提供結果の確認

`lithosharp build` の後で `dist/llms.txt` を開きます。公開先のパスからいくつかの項目をたどり、Markdown 版の見出しやリンクを HTML 記事と照合します。

## キャッシュと依存入力

入力と出力に変更がなく、検査済みの場合は、索引を含む出力を再利用できます。公開先やタイトルの変更は、ほかの文書のリンクや索引に影響する場合があります。出力は一式で管理します。

## 部分ビルドと削除と無効化

ページを非公開に変えたら再ビルドし、公開ページ、Markdown 版、索引の項目がなくなったことを確認します。配信先や HTTP キャッシュに残る古いコピーも取り除いてください。

## Qualityと配信の検査

転送後は[既存の出力を検査](generated-output-checks.ja.md)します。配信先のステータスコード、コンテンツの種類、応答本文を確認します。存在しない Markdown ファイルに対して HTML のホームページが返らないことも確認してください。

## AI クライアントが読むファイルを選ぶ

記事名とリンクの一覧には `llms.txt` を使います。特定の見出しや API について調べるときは、[JSON 索引を検索](agent-ready-metadata.ja.md)して該当する Markdown だけを取得します。オフラインで全文を使う場合は `llms-full.txt` をビルドのバージョンと一緒に保存します。

## MCP でローカルサイトを検索する

[サイトをビルド](quickstart.ja.md)したら、MCP クライアントで標準入出力（`stdio`）を選びます。実行ファイルには CLI のパスを、引数には `mcp` と `MyDocs/dist` の絶対パスを別々に指定します。作業ディレクトリから起動するコマンドは `.tools/lithosharp mcp MyDocs/dist` です。プロセスは標準入力からの要求を待ちます。プレビューの起動は不要です。

`llms-index.json`、`search-index.json`、Markdown 版の記事、生成された `search/` 内のファイルは一緒に保管します。ネイティブ版 CLI は SDK を使わずにローカルで読み込みます。非公開の文書を扱う前に、クライアントがどのデータをモデルに送るか確認してください。

生成済みのディレクトリを指定すると、サーバーは最初の問い合わせで索引を読み込みます。Markdown 版の記事は、読み込んだものから順にメモリに保持します。起動したままファイルを差し替えると、新旧の内容が混在するおそれがあります。サイトをビルドし直したら `lithosharp mcp` を再起動してください。プロジェクトを指定した場合は、プレビューのビルド結果が変わると索引も更新されます。

| ツール | 引数の例 | 取得できる情報と使い方 |
| --- | --- | --- |
| `search_docs` | `{"query":"インストール","limit":3}` | 関連する節が原稿のパス、抜粋、URL とともに並びます。出典には見出しのアンカーを含む URL を使います。 |
| `get_section` | `{"pathOrUrl":"setup.md","anchor":"インストール"}` | クイックスタートで作った記事の該当する節を取得します。検索結果の URL を `pathOrUrl` に渡すこともできます。アンカーを省くと、記事の冒頭と見出し ID が返ります。 |
| `get_api_symbol` | `{"symbol":"O:POST webhook:orderCreated"}` | [OpenAPI の例](cli.ja.md#openapi-リファレンスを公開する)にある操作の宣言、リクエスト、レスポンス、関連ガイドを取得できます。 |

検索結果は既定で最大 8 件です。`limit` は 1〜20 で指定できます。検索と節の取得では、サーバーの `--max-tokens`（既定は 4,000）より小さい値を `maxTokens` で指定できます。トークン数は概算です。本文が途中で切れたら、節を絞るか上限を増やしてください。

### API の宣言を調べる

.NET のドキュメント ID（`M:Store.Cart.Clear`）、操作の ID（`O:GET /items`）、スキーマの ID（`S:Order`）などを指定します。複数の宣言が該当すると、エラーに候補の ID が並びます。候補から完全な ID を選び、もう一度問い合わせてください。オーバーロードを区別するには、引数の型まで含めます。

`get_api_symbol` が成功すると、`symbol`、`url`、`signature`、`description`、`parameters`、`guides` が返ります。各パラメーターには `name` と `description` が、各ガイドには `title`、`url`、`sourcePath` が入ります。

| 追加項目 | 返される条件 |
| --- | --- |
| `requestBody` | 操作や Webhook のページにリクエスト本文の節がある場合 |
| `responses` | 操作や Webhook のページにレスポンスの節がある場合 |
| `properties` | スキーマのページに必須または任意のプロパティが並んでいる場合 |

追加項目の値は Markdown 形式の文字列です。メディアタイプ、例、スキーマへの参照を確認できます。該当する節がない項目は省略されます。公開された宣言を引用する際は `url` を使います。

### 信頼できるプロジェクトでコード例を確認する

信頼できるプロジェクトでコンパイラを導入済みなら、`lithosharp mcp MyDocs --allow-compile` で `verify_csharp_snippet` を有効にできます。たとえば `{"code":"int n = 42;"}` を渡すと、コード例を実行せずにコンパイルの診断を返します。生成済みサイトを指定した場合、このツールは使えません。プロジェクトを指定すると、コード例の検査を無効にしていても、ビルドターゲット、ファクトリや MDX のコードが動くことがあります。

### Skills over MCP で記事を調べる

[Skills over MCP](https://modelcontextprotocol.io/extensions/skills/overview) に対応したクライアントは、`skills/list` または `skills/get` で `skill://lithosharp-query/SKILL.md` を取得対象として確認できます。`resources/read` は CLI に同梱したスキル本文と API の参照資料だけを返します。プロジェクトにある同名ファイルは配信しません。クライアントで読み込みを許可する前に、接続先とスキルの内容を確認してください。

たとえば「レイアウトを作る手順を出典付きで教えて」と尋ねるときは、`search_docs` で「レイアウト作成」を検索し、該当する URL をアンカーごと `get_section` に渡します。シグネチャを調べる場合は、オーバーロードを区別できる完全なドキュメント ID を `get_api_symbol` に渡します。

Copilot CLI 1.0.129 で試すには、`MCP_SKILLS=true` を設定してクライアントを起動し、サーバーに接続して `/skills list` を実行します。サーバー名が `litho` なら `mcp:litho:lithosharp-query` と表示されます。読み込みの確認が出たら、内容を確認して必要な場合だけ許可してください。

スキル配信に未対応のクライアントでも、MCP のツールは直接使えます。ローカルのスキルを読み込める場合は、ネイティブ版の ZIP から `skills/lithosharp-query` をフォルダーごとクライアントのスキル用ディレクトリにコピーします。
