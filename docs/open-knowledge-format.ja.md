# Open Knowledge Format の仕様と制約

[English](open-knowledge-format.md)

LithoSharp はローカルにある [OKF 0.2](https://github.com/GoogleCloudPlatform/open-knowledge-format/blob/ad30107c31c06aec8a7d5636e0d1058118604e6f/SPEC.md) と [OKF 0.3](https://github.com/open-knowledge-format/open-knowledge-format/blob/527e81aff55992be21507e97004286789126f88c/SPEC.md) のバンドルを読み取ります。バンドルには概念、インデックス、ログ、補助ファイルを含められます。検査と保存の処理では、スクリプトの実行や参照先 URL へのアクセスを行いません。

## 検査と検証

```sh
lithosharp okf inspect --input knowledge --format json --as-of 2026-11-13T00:00:00Z
lithosharp okf validate --input knowledge --strict-lint --format sarif
```

選択したディレクトリを直接読み取ります。鮮度の判定を再現するには、`--as-of` にオフセット付きの日時を指定します。`--max-files`、`--max-discovery-entries`、`--max-file-bytes`、`--max-bundle-bytes` は検索や読み込みの上限です。読み込みの完全性と仕様への適合はそれぞれ確認します。構造上の不備があれば検査は失敗します。`--strict-lint` を指定すると警告も失敗として扱います。

### バンドルのバージョン宣言

ルートの `index.md` に、引用符で囲んだ文字列で `okf_version` を指定します。

```markdown
---
okf_version: "0.3"
---
# ナレッジ

[売上](metrics/revenue.md)
```

概念には空でない文字列の `type` が必要です。0.3 では型のない Markdown は概念として扱わず、ドットから始まるパスは対象外です。`log.md` にはフロントマターを記入しません。0.2 では型のない概念はエラーになります。どちらも `index.md` と `log.md` は概念に含めません。通常の Markdown サイトにはバージョン宣言は不要です。

## メタデータを変更せずに読む

`okf inspect --format json` でメタデータと診断を確認します。0.3 では、メタデータ内の相対パスは記載した文書のディレクトリを基準にします。先頭がスラッシュのパスはバンドルのルートを基準にします。日付だけの値は UTC の午前 0 時を示します。時刻も指定する場合はオフセットが必要です。

0.3 では `generated.at` より前の検証記録を履歴として残します。現在の記録、日時、出典をそれぞれ確認してください。`HumanReviewed` などの表示は記載されたメタデータに基づきます。本人の確認や、内容の正しさの検証は別途必要です。

## Docs サイトにバンドルを追加する

`lithosharp.json` に `bundles` を追加します。次の例では、隣のディレクトリから索引と選んだノートを公開します。`content/` に通常の記事を置いて一緒に公開することもできます。バンドルだけで構成するサイトには原稿ディレクトリは不要です。

```json
{
  "bundles": [
    {
      "path": "../knowledge",
      "routePrefix": "knowledge",
      "includePaths": ["index.md", "wiki/"]
    }
  ]
}
```

| 設定 | 既定値 | 動作 |
| --- | --- | --- |
| `path` | 必須 | プロジェクトからの相対パス。プロジェクト内か親ディレクトリの配下にあるローカルのフォルダーを指定します。範囲外のパスやシンボリックリンクは使えません。 |
| `routePrefix` | `"knowledge"` | バンドルごとに異なる公開先の接頭辞を指定します。 |
| `includePaths` | `[]` | 空ならすべてのパスが候補です。ファイル名の完全一致か、末尾に `/` を付けたディレクトリで絞り込めます。 |
| `excludePaths` | `["raw/", "archive/"]` | 指定したファイルとディレクトリ配下を除外します。`includePaths` より優先します。 |
| `excludeTypes` | `["raw-source"]` | 指定した OKF の型を除外します。 |
| `includeDrafts` | `false` | `draft` のノートを公開します。 |
| `includeDeprecated` | `true` | 廃止したノートも公開します。`superseded_by` の参照先が公開されていれば、そちらに案内します。 |
| `includeLogs` | `false` | 変更履歴を公開します。 |
| `includeAuxiliary` | `false` | 選択した Markdown 以外のファイルをコピーします。 |

配列を指定すると既定値を置き換えます。除外条件を変更したら公開対象を確認してください。除外したファイルへのリンクはクリックできない `span` になります。ラベルや `data-okf-target` から参照先の名前が分かることがあります。機密情報を本文やリンク先に含めないでください。

`[^spec]` を出典と結び付けるには、出典の 1 件にだけ `sources[].id` として `spec` を指定します。ラベルと ID は大文字と小文字も含めて一致させてください。空の ID や重複する ID は照合に使えません。本文に脚注の定義があれば、そちらを優先します。公開ファイルや HTTP(S) の出典にはリンクを付け、それ以外の出典はテキストで表示します。解決できない脚注は診断に残ります。

YAML ヘッダーに `sharpdeps.symbols` を指定すると、設定済みの .NET や OpenAPI のページとノートを関連付けられます。入れ子のマッピングとドット区切りのキーの両方を使えます。設定例と公開前の検査は[設計ノートと .NET API をつなぐ](knowledge-network.ja.md)をご覧ください。

## C# から公開する

JSON で追加したときと同じ既定値を使うには、`OpenKnowledgePublishOptions` を渡します。`asOf` を受け取る従来のメソッドは既定で下書きも含めます。変更履歴、原資料や補助ファイルも公開対象になるため、事前に確認してください。

```csharp
using LithoSharp;
using LithoSharp.Configuration;

public sealed class KnowledgeFactory : ISiteFactory
{
    public Task<DocsSite> CreateAsync(SiteFactoryContext context,
        CancellationToken cancellationToken = default) =>
        DocsSite.FromOpenKnowledgeAsync(
            Path.Combine(context.ProjectDirectory, "knowledge"),
            new SiteSettings { Title = "Knowledge", BaseUrl = "https://example.org/" },
            new OpenKnowledgePublishOptions { IncludePaths = ["index.md", "wiki/"] },
            cancellationToken);
}
```

## 既存のバンドルを保持する

```sh
lithosharp okf export --input knowledge --output exported-knowledge --format json
```

新しい出力先を指定します。エクスポートは取得したバイト列を維持します。コピーを使う前に、レポートを確認してパスとハッシュを照合します。

## 新しい OKF を明示的に作る

`lithosharp.json` に `"okf": true` を指定すると、公開記事を含む 0.3 のバンドルを `knowledge/` 以下に新しく生成します。生成先のパスは空けてください。既存のバンドルのバイト列を正確に保つには `okf export` を使います。

HTML の URL 形式にかかわらず、ルートの `knowledge/index.md` に各概念への相対リンクを出力します。原稿の `guide.md` は同じ名前で保存します。予約名との衝突を避けるため、`dir/index.md` は `dir/overview.md`、`log.md` は `log-article.md` などに変換します。公開前に `lithosharp okf validate --input dist/knowledge --strict-lint` を実行してください。

概念同士のリンクは相対 `.md` パスになります。空白は `%20` で表し、見出しの参照先も引き継ぎます。API ページや HTML でしか参照できない脚注には公開 URL を使います。記事の説明と `sharpdeps.symbols` は YAML ヘッダーに残ります。

## 記事の索引とバンドルを使い分ける

ツールに公開記事を 1 件ずつ読ませる場合は [Agent Ready](agent-ready.ja.md) を使います。受け取る側が独自の索引とメタデータを持つバンドルを必要とする場合は OKF を選びます。出力後にプロジェクトのディレクトリから `lithosharp okf validate --input dist/knowledge --format json` を実行し、結果を確認してから配布します。
