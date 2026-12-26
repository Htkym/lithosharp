# Agent Readyの公開Markdown

[English](agent-ready.md)

既定では、各記事の Markdown 版、テキストの一覧、JSON の索引を公開します。ツールから記事を読む場合に利用できます。配信前に Markdown 版の内容を確認してください。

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

標準入出力で通信するサーバーとして `lithosharp mcp MyDocs/dist --max-tokens 4000` を起動します。生成した索引、検索チャンク、Markdown ミラーは一緒に保管してください。`search_docs` で日本語の複合語や API 名を検索し、結果の URL とアンカーを `get_section` に渡すと該当箇所を読めます。`get_api_symbol` には `M:Store.Cart.Clear` や `O:GET /items` などの ID を指定します。

生成済みサイトの参照に SDK は不要です。信頼できるプロジェクトでコンパイラを導入済みなら、`lithosharp mcp MyDocs --allow-compile` で `verify_csharp_snippet` を有効にできます。コード例は実行せず、コンパイラの診断を返します。プロジェクトの評価や MDX の描画ではプロジェクト内のコードが動く場合があるため、信頼できない原稿には生成済みサイトを使ってください。

### Skills over MCP で記事を調べる

[Skills over MCP](https://modelcontextprotocol.io/extensions/skills/overview) に対応したクライアントは、`skills/list` または `skills/get` で `skill://lithosharp-query/SKILL.md` を取得対象として確認できます。`resources/read` は CLI に同梱したスキル本文と API の参照資料だけを返します。プロジェクトにある同名ファイルは配信しません。クライアントで読み込みを許可する前に、接続先とスキルの内容を確認してください。

たとえば「レイアウトを作る手順を出典付きで教えて」と尋ねるときは、`search_docs` で「レイアウト作成」を検索し、該当する URL をアンカーごと `get_section` に渡します。シグネチャを調べる場合は、オーバーロードを区別できる完全なドキュメント ID を `get_api_symbol` に渡します。

スキル配信に未対応のクライアントでも、MCP のツールは直接使えます。ローカルのスキルを読み込める場合は、ネイティブ版の ZIP から `skills/lithosharp-query` をフォルダーごとクライアントのスキル用ディレクトリにコピーします。
