# LithoSharp.CodeFixes でコードを修正する

[English](https://github.com/Htkym/lithosharp/blob/main/src/LithoSharp.CodeFixes/README.md) | [日本語](https://github.com/Htkym/lithosharp/blob/main/src/LithoSharp.CodeFixes/README.ja.md)

`LithoSharp` は Analyzer、Generator、IDE 用の CodeFix を同梱しています。CodeFix は Roslyn 5.0 の Workspaces API を使用します。コンパイラーでは Analyzer と Generator だけが動作し、Core ランタイムのコードを実行しません。

```xml
<PackageReference Include="LithoSharp" Version="6.3.0" />
```

LSA1401 は検証済みで最新の入力に一致する Closed マニフェストを使う呼び出しで、直接記述されたリテラル引数だけを、一意の生成 PageRef の `Route.PublicPath` に置き換えます。元の `Manifest.GetUrl` のレシーバー、オーバーロード、実行時のガードは維持します。生成された Pages の初期化子はすべて検証済みの不変カタログへの正規形で副作用のない参照でなければなりません。Open、古い、曖昧、手書き、副作用のある参照や、証明できない参照には修正を提示しません。

修正アクションは現在のコンパイラー入力を再検証し、古いワークスペースのスナップショットを拒否します。標準の CodeAction のプレビューと元に戻す操作を利用できます。文書、プロジェクト、ソリューション単位の FixAll は、それぞれの対象を元のプロジェクトのコンパイル結果で証明し、独立したリテラルの置換を一括して不可分に適用します。証明できない対象がある場合や、途中でソリューションが編集された場合は、アクション全体を適用しません。プロジェクトとソリューション単位のアクションは、リンクファイルと、編集可能な元のソース文書がない診断も拒否します。未対応のコンパイル参照など、最新のマニフェストを証明するための既存の制限は引き続き適用されます。存在しないルート、生の HTML、見出し、任意の URL 式を推測で修復することはありません。

詳細は [Analyzer ガイド](../LithoSharp.Analyzers/README.ja.md)を参照してください。

## ルートの修正結果を確かめる

LSA1401 の修正後に再ビルドし、生成されたリンクの URL を以前の公開先と比べます。ファイルの移動後に修正候補が消えた場合は、カタログを再生成し、対象に一致する参照が 1 件かどうかを確認してください。
