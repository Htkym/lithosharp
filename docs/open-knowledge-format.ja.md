# Open Knowledge Format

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

## 既存の Docs パイプラインを使う

C# のファクトリから、共通のレンダラーを使って手元のバンドルを公開できます。`includeDrafts` を明示し、公開前に補助ファイルの内容を確認してください。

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
            asOf: DateTimeOffset.Parse("2026-11-13T00:00:00Z"),
            includeDrafts: false, cancellationToken: cancellationToken);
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

## 記事の索引とバンドルを使い分ける

ツールに公開記事を 1 件ずつ読ませる場合は [Agent Ready](agent-ready.ja.md) を使います。受け取る側が独自の索引とメタデータを持つバンドルを必要とする場合は OKF を選びます。出力後にプロジェクトのディレクトリから `lithosharp okf validate --input dist/knowledge --format json` を実行し、結果を確認してから配布します。
