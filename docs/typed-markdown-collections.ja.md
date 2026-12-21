# 型付き Markdown コレクション

[English](typed-markdown-collections.md)

複数の記事で C# の入力規則を共有する場合に、型付きコレクションを使用します。通常のページは [JSON の設定](docs-template.ja.md)だけで作成できます。

## サイト生成との接続

[プロジェクトファイルの例](source-generators.ja.md)を使用し、次のファクトリを `GuideFactory.cs` に保存します。モデルではタイトルを必須にし、下書きかどうかを公開判定に使います。

```csharp
using LithoSharp;
using LithoSharp.Content;
using LithoSharp.Pages;

[StaticContentCollection(typeof(GuideHeader), typeof(ContentEntry<GuideHeader, string>),
    "guides", InputRoot = "guides")]
public static partial class Guides { }

public sealed class GuideHeader
{
    public required string Title { get; init; }
    public bool Draft { get; init; }
}

public sealed class GuideFactory : ISiteFactory
{
    public async Task<DocsSite> CreateAsync(SiteFactoryContext context,
        CancellationToken cancellationToken = default)
    {
        var loader = MarkdownContentCollectionLoader<GuideHeader>.FromCatalog(
            Guides.Catalog, context.ProjectDirectory,
            entry => new PageMetadata(entry.FrontMatter.Title, draft: entry.FrontMatter.Draft),
            Guides.Binder);
        var loaded = await loader.LoadAsync(cancellationToken);
        if (!loaded.IsSuccess || loaded.Collection is null)
            throw new InvalidDataException(string.Join("\n", loaded.Diagnostics.Select(d => d.Message)));

        var pages = loaded.Collection.ToPages(entry => entry.Body, DateTimeOffset.UtcNow).ToArray();
        if (pages.Length == 0)
            throw new InvalidDataException("No published guides.");
        return new DocsSite { Pages = pages };
    }
}
```

`DocsSite.Pages` に原稿を登録する場合は、公開するすべての原稿をその一覧に含めます。公開期間を指定するサイトで同じビルド結果を再現するには、公開判定の基準時刻を固定してください。

## Markdown プロファイルと静的コンポーネント

各記事に共通の Markdown レンダラーを使います。名前付きコンポーネントを使う場合は `DocsSite.Component` に関数を登録します。生成したバインダーで属性を検査し、`HtmlNode` を返します。[Markdown とコンポーネント](markdown-profiles.ja.md)に例があります。

## 集約ページの生成

一覧ページも `GuideSource` として登録します。公開対象の記事から Markdown を組み立て、原稿のパスと公開先をほかのページと重複しないように指定します。記事の一覧や件数を求める前に下書きを除外してください。

## ファイルの検出と識別情報

入力は `AdditionalFiles` で指定します。入力ルート、コレクション ID、公開先の指定は、宣言とプロジェクトで揃えます。複数の章で `intro.md` を使う場合は、ID にディレクトリ名を含めます。実行時にローダーが検出した入力を、コンパイル済みのカタログと照合します。

## フロントマターの区切り

型付きの記事は、先頭に `---` だけの行で囲んだ YAML マッピングを置きます。文字コードは UTF-8 です。通常の記事では先頭の H1 をタイトルにできますが、型付きコレクションではモデルが求める必須項目を記入してください。

## コードの取り込みと本文解析

C# のコード例には[検査対象のコードフェンス](code-example-verification.ja.md)を使います。`file` には文書からの相対パスで C# ファイルを指定します。原稿をメモリ上で生成する場合は、コンパイラーがソースを参照できるよう、`Path` を設定済みの `contentDir` に合わせます。

## YAML の規則

キーには文字列を使い、値はキーごとに 1 つ、変換先の型に合わせて記入します。バージョンを文字列として扱うときは引用符で囲みます。重複するキー、エイリアス、マッピング以外のルートは検査に失敗します。

### 読み書きと属性の移行

項目名を明示するには `ContentName`、入力対象から外すには `ContentIgnore` を使います。`ContentRequiredWhen` で、特定の状態に限って項目を必須にできます。独自の規則を移す前に[制約のガイド](semantic-constraints.ja.md)をご覧ください。

## 診断と失敗時の動作

コレクションを使う前に `IsSuccess` と診断一覧を確認します。ヘッダーに問題があれば原稿を修正し、入力ファイルの構成を変更したらカタログを再ビルドします。[診断一覧](diagnostics.ja.md)も参照してください。

## 例

`guides/setup.md` を作成し、`lithosharp build Guide.csproj` を実行します。この例の出力先は `guide/setup/index.html` です。

```markdown
---
title: 準備
draft: false
---
# 準備

## インストール

CLI をインストールします。
```

## 本文の編集とルート変更を比べる

`lithosharp serve Guide.csproj` を実行し、`guides/setup.md` の本文を編集してプレビューを確認します。次に登録対象の記事を追加します。本文の編集ではファクトリのアセンブリを再利用できますが、生成対象のルートが増えた場合はカタログの再構築が必要です。[差分ビルド](incremental-builds.ja.md)で条件を確認できます。
