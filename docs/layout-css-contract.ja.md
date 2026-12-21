# レイアウトとコンポーネント CSS の契約

[English](layout-css-contract.md)

設定全体は [Docs の設定](docs-template.ja.md)を参照してください。`theme.cssFiles` を指定すると、`assets/site.css` の後に独自のスタイルシートを読み込みます。スタイルシートは `publicDir` またはプロジェクトのディレクトリに置きます。

既定のレイアウトにはヘッダーとフッター、`main` 領域、`.docs-nav` メニュー、本文の `article#docs-main`、目次の `.docs-toc` があります。対象の見出しがないページでは目次を省きます。検索を有効にするとヘッダーに入力欄が表示されます。検索ページには専用の入力欄があります。

```css
:root {
  --link: light-dark(#005b56, #87e1ce);
  --rule: light-dark(#ceddd8, #405a55);
}
.docs-nav a[aria-current="page"] { font-weight: 700; }
article h2 { scroll-margin-top: 1.5rem; }
article pre { overflow-x: auto; }
:focus-visible {
  outline: 3px solid var(--link);
  outline-offset: 3px;
}
```

`DocsSite.Navigation` を独自に実装する場合は、メニューの名前と現在のページを示す属性を付けてください。[公式サイトのメニュー](../site/WebsiteMenu.cs)では、グループ分け、言語の切り替え、前後のガイドへのリンクを実装しています。JavaScript を使えない場合も移動できるように、通常のリンクを使います。

## テーマの切り替え

既定のスタイルは `color-scheme: light dark` を使います。境界線、リンク、入力欄、コードの背景に両方の配色を指定します。システムのテーマを切り替えて、キーボードのフォーカス、長い見出し、モバイル端末のメニューを確認してください。配信先では CSS やコンテンツのポリシーが異なる場合があるため、公開後もブラウザーで確認します。

## 固定ヘッダーと見出しの位置を確認する

見出しへのリンクを直接開き、次に検索と目次から同じ節へ移動します。画面幅を狭くしても、見出しがヘッダーに隠れず、Tab キーで次の操作対象に移ったときにフォーカスが見えることを確認します。
