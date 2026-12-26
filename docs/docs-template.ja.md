# Docsテンプレートの設定

[English](docs-template.md)

`lithosharp init MyDocs` で作成した `MyDocs/lithosharp.json` を次の設定に置き換えます。ビルドする前に `MyDocs/public/manual.css` を用意してください。

```json
{
  "$schema": "https://raw.githubusercontent.com/Htkym/lithosharp/main/schemas/lithosharp.schema.json",
  "site": {
    "title": "Field manual",
    "baseUrl": "https://example.org/manual/",
    "language": "ja",
    "timeZone": "UTC"
  },
  "template": {
    "compactHome": true,
    "showTopicCards": true,
    "collapseTopics": true,
    "enableHeaderSearch": true
  },
  "footer": "Field manual",
  "theme": { "cssFiles": ["manual.css"] },
  "contentDir": "content",
  "publicDir": "public"
}
```

## 型付きコンテンツとDocsの表示

JSON プロジェクトは `contentDir` の下にある Markdown を読み取ります。C# プロジェクトでは、[型付きコレクション](typed-markdown-collections.ja.md)が返す `GuideSource` を `DocsSite.Pages` に登録できます。どちらもページのテンプレートと公開先の検査は共通です。

## サイト共通のナビゲーション

JSON プロジェクトでは [`sidebar` と `locales` の設定例](cli.ja.md)を参照してください。グループは指定順に並びます。各グループではまず `pages` に並べた順に原稿を表示し、次に `prefix` で指定したディレクトリに残っている原稿を加えます。同じ原稿を複数回指定することはできません。言語切替では `guide.md` と `ja/guide.md` のように、言語別のプレフィックスを除いたパスが同じ原稿を対応付けます。

101 ページ以上のサイトでは既定のサイドバーに現在のグループのリンクが表示され、記事の末尾から前後の記事に移動できます。ほかのグループを開くと、共通の `assets/nav-*.json` を読み込みます。HTML と一緒に配信してください。

複数のコレクションをまとめるには、C# ファクトリで `DocsSite.Navigation` を指定します。この関数は、各ページの公開 URL と現在のページの URL、言語を受け取り、構造化したノードを返します。次はプロパティの初期化に使える例です。

```csharp
Navigation = context => HtmlNode.Element("nav", context.Entries.Select(entry =>
    new HtmlNode("a", entry.Title).With(("href", entry.Url),
        ("aria-current", entry.Url == context.Url ? "page" : null))).ToArray())
    .With(("aria-label", "Manual"))
```

グループ分け、言語の切り替え、前後のページへのリンクは[公式サイトのメニュー](../site/WebsiteMenu.cs)に例があります。

## エラーページとContent Security Policy

存在しない URL には、配信サーバーがステータス 404 で `404.html` を返すように設定します。スクリプト、スタイルシート、フォント、画像に関するポリシーは実際の出力で確認してください。サイト内検索は、同じ配信元からインデックスと分割ファイルを取得します。

## 標準の表示設定

| 設定 | 効果 |
|---|---|
| `compactHome` | 自動生成するホームページで長い説明を省きます |
| `showTopicCards` | ホームページにトピックへのリンクを表示します |
| `showStartLink` | 最初のガイドへのリンクを表示します |
| `collapseTopics` | 既定のメニューでトピックを折り畳めるようにします |
| `enableHeaderSearch` | ヘッダーに検索欄を表示します |
| `stripLeadingH1` | 先頭の H1 を重複させずに記事のタイトルとして扱います |
| `urlStyle` | `html` ファイルまたは `clean` 形式のディレクトリ URL を選びます |
| `routePrefix` | 記事の公開先に共通の接頭辞を付けます |

最後の 3 項目は設定のルートに記述します。独自の `index.html` を登録すると、自動生成するホームページに代わって表示されます。

## 設定・部品・独自レイアウトの使い分け

最初に [CSS のガイド](layout-css-contract.ja.md)を確認します。メニューにはナビゲーション関数、本文の登録済み部品には `DocsSite.Component`、旧アンカーには `GuideSource.AnchorAliases` を使います。

### テンプレート間で共通のテーマ設定

既定のスタイルはブラウザーの配色設定に従います。独自の色はライトとダークの両方で確認してください。

### 共通ヘッダーの拡張

検索欄を表示するには `enableHeaderSearch` を有効にします。サイト固有のリンクはナビゲーションに組み込むと、現在のページに応じてリンク先を指定できます。

### 本文位置の安定とフッターの高さ

長い翻訳タイトル、狭い画面、キーボードフォーカス、レベル 2 の見出しがないページを試してください。目次がない場合も本文を読めることを確認します。

## サンプルの 2 ページでナビゲーションを試す

[クイックスタート](quickstart.ja.md)の `welcome.html` から「インストール」の節へ移動し、ヘッダーの検索でも同じ見出しを探します。手元では動くリンクが公開後に切れる場合は、テンプレートを変更する前に、出力されたパスと `site.baseUrl` を照合してください。
