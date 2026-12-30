# 変更履歴

[English](CHANGELOG.md)

## 6.3.0

- .NET 10 だけの環境でも `LithoSharp.Tool` に同梱したコンパイラーとカード生成ツールを使えます。C# だけを編集したときは、ジェネレーターが変更のない Markdown の検証結果を再利用します。
- OpenAPI 3.1 の Webhook、名前付きの例、スキーマ間のリンクに対応しました。MCP の `get_api_symbol` でリクエスト本文、応答、プロパティを確認できます。
- `api-diff` が原稿の構文木を再利用します。Syntamark 4.1.0 が OKF の引用を解決し、コードフェンス内の位置を原稿に対応付けます。記事のキャッシュを分割して圧縮しました。[6.2 からの更新手順](docs/migration-6.3.ja.md)を参照してください。

## 6.2.0

- `bundles` で OKF バンドルから選んだノートをサイトに追加できます。原資料、アーカイブ、下書き、変更履歴、補助ファイルは既定で除外します。
- `sources[].id` を脚注の出典として解決します。Syntamark 4.0.2 によりタイトル付きのアラートも描画できます。
- `sharpdeps.symbols` でノートと API リファレンスを結び、MCP や `api-diff` で関連ノートを調べられます。OKF 出力には記事間の相対リンクとシンボルを残します。[使い方ガイド](docs/knowledge-network.ja.md)を追加しました。

## 6.1.0

- `lithosharp mcp` で、生成済みサイトやローカルプロジェクトの検索、節の取得、API の確認ができます。Skills over MCP に対応し、`lithosharp-query` を同梱しました。VS Code 拡張 0.8.0 は信頼済みワークスペースでサーバーを登録します。
- `api.openapi` で OpenAPI 3 の操作とスキーマを公開できます。`api-diff` は .NET と OpenAPI の変更を調べ、影響を受ける記事やコード例の位置を報告します。
- `translation` は英日原稿の更新状況と構造を検査します。`proofread --git-diff` で校正の対象を変更ファイルに絞れます。信頼できるコード例を実行する場合は `test-examples` を明示的に呼び出します。
- `sidebar` と `locales` でナビゲーションを設定できます。大規模サイトでも現在のグループと前後のページへのリンクを HTML に出力します。コードの色分けと行の強調はビルド時に行います。`"okf": true` は OKF 0.3 を生成します。
- ビルド間で記事、検索索引、API、MDX、ソーシャルカードの処理結果を再利用します。ファイルの内容を照合するには `--verify-hashes`、既存のアセンブリを使うには `--no-build` を指定します。
- プレビューでは MDX と C# のワーカーを再利用します。アセットが変わらず MDX の対話部品がないページは、スクロール位置と検索語を保ったまま更新します。言語サーバーは開いている文書を優先し、残りを並列に解析します。

## 6.0.0

このメジャーリリースでは NuGet パッケージを 4 件にまとめ、同じリリースの CLI でエディターをサポートします。[導入手順](docs/distribution.ja.md)と [v5 から v6 への移行表](docs/migration-6.0.ja.md)をご覧ください。VS Code 拡張の対象バージョンは 0.7.0 です。

- Markdown の解析が `LSM013` で止まった場合、直前の正常なプレビューを維持します。起動中や再ビルド中にファイルが変わった場合は、生成したルートと原稿の構成を照合します。
- 旧見出しへのリンクを別名で維持し、ページ、目次、Markdown 索引で同じ見出し ID を使います。
- `lithosharp init` で Markdown のガイドを作成できます。ネイティブ CLI がビルド、プレビュー、言語サーバーの処理を担います。C# ファクトリからも共通の `DocsSite` を使えます。
- `build` は一時ディレクトリで出力を検証してから公開します。検証だけの場合は `--dry-run` を指定し、生成済みファイルの検査には `verify-dist` を使います。管理ファイルと配信マニフェストは公開先の外に保存します。
- 先頭の H1 をタイトルに使い、元のアンカーを残します。原稿間の相対リンクは公開 URL に変換し、参照先がなければ原稿内の位置を報告します。ナビゲーション、見出し単位の検索、Markdown 版の出力には同じ描画結果を使います。
- プロジェクトやソリューションから API ページを生成し、`sharpdeps.symbols` でガイドと結び付けます。`csharp verify` を指定したコード例はコンパイルして検査します。Agent Ready に全文出力とページごとの推定トークン数を追加しました。ソーシャルカードの既定形式は SVG です。
- エディターは編集した範囲を言語サーバーに送ります。校正の指摘箇所を原稿上で確認し、置換のプレビューや SARIF 出力を利用できます。
- ソースジェネレーター、静的解析、コード修正、画像機能を `LithoSharp` に統合しました。用途に合わせて `LithoSharp.Tool`、`LithoSharp.Mdx`、`LithoSharp.Testing` を追加してください。
- サイト生成、コンパイラー拡張、エディターの診断、校正に Syntamark 4.0.1 を採用しました。既定のプロファイルは `syntamark/4` です。移行時に[見出しの ID と脚注](docs/syntamark-contracts.ja.md)を確認してください。

## 5.0.0

このバージョンは LithoSharp の NuGet パッケージ 9 件すべてのリリース対象です。VS Code 拡張機能は独立したスケジュールで 0.6.0 を対象としています。提供状況は [NuGet](https://www.nuget.org/packages/LithoSharp) と [VS Code Marketplace](https://marketplace.visualstudio.com/items?itemName=htkym.lithosharp) で確認してください。更新手順とランタイムの互換性は [5.0 移行ガイド](docs/migration-5.0.ja.md)を参照してください。

- Core、Mdx、Images、Testing、Tool のアセットを `net10.0` と `net11.0` の両方で提供します。4 つのテンプレートすべてで `Framework` パラメーターの既定値は `net10.0` です。.NET 11 を選ぶ場合は `--framework net11.0` を指定します。
- 公式の Syntamark 3.0.0 の runtime／Source ペアを採用しました。ランタイムは両ターゲットのアセンブリを含み、.NET 11 上の LithoSharp 向け `InternalsVisibleTo` アクセスを維持します。`Syntamark.Source` を直接コンパイルするプロジェクトでは C# 14 以降が必要です。
- VS Code 拡張機能 0.6.0 に `RollForward=Major` 指定の `net10.0` 言語サーバーを同梱しました。.NET 10、.NET 11、または両方を備えた環境で動作します。
- `net11.0` の経路で .NET 11 のプロセス API を使い、ハンドルの継承を制限して、Windows と Linux で MDX ワーカーとサイトホストを親プロセスに結び付けました。終了処理では標準出力と標準エラー出力の読み出しに上限を設けているため、末尾の診断出力が途中で切れる場合があります。
- 内部で `System.Threading.Lock`、`GeneratedRegex`、一部の C# 14 および C# 15 の機能を採用しました。公開 API は 4.0.0 との互換性を維持し、`union` 型や `closed` 型を公開しません。PNG コーデックは .NET 11 で `ZLibEncoder` と `ZLibDecoder`、.NET 10 で `ZLibStream` を使います。
- 生成コードで `union`、`closed`、`with` などの識別子を `@` でエスケープし、C# 14 と 15 の利用側プロジェクトでジェネレーター、アナライザー、コードフィックスを検証しました。コンパイラーコンポーネントは .NET 10 SDK との互換性のため `netstandard2.0` と Roslyn 4.14.0 を維持しています。
- ターゲット間で MDX ブラウザーバンドルのパスを安定化し、バンドル再利用時にパッケージ解決の入力を追跡するようにしました。リポジトリのウェブサイトは `net11.0` を対象にし、サンプルは `net10.0` を維持しています。
- 監視キューのあふれをバリアの受け付けおよび停止とアトミックに記録するようにしました。正常停止時は受け付け済みの変更を処理し切り、保留中の取りこぼしを報告します。この順序は CI 上の境界付き TLA+ モデルと TLC 1.7.4 で検証します。[形式検証ガイド](docs/formal-verification.ja.md)を参照してください。
- CI で両方のフレームワークターゲットをテストしてインストールしたツールと拡張機能を検証するとともに、パック済みの Docs テンプレートから `net10.0` サイトをビルドする SDK 10 専用ジョブを別に設けています。NuGet 公開前の Linux リリース検証を必須にしました。

## 4.0.0

- 移行: OKF バンドルの検証とサイト生成には、ルートの `index.md` に引用符付きの `okf_version: "0.2"` または `okf_version: "0.3"` が必要です。従来の規則を使う場合は `"0.2"` を指定してください。通常の Markdown には影響しません。
- OKF 0.3 では、生成日時より前の検証記録は履歴として保持し、信頼性の判定には使いません。日付だけの値は UTC の 0 時として扱います。先頭にスラッシュがないメタデータのパスは、文書と同じディレクトリから解決し、バンドルのルートは再検索しません。
- 検証に失敗しても、すべてのファイルを取得できていれば元のバイト列のままエクスポートできます。計算の実行や実行結果の証明は行いません。エディター上の診断と参照編集は 0.3 の規則を使わないため、検証には `lithosharp okf validate` を使ってください。

## 3.1.0

- Docs と MDX の目次で現在の見出しを強調するようにしました。JavaScript が無効な場合も、通常のリンクとして利用できます。

- `DocsSiteTemplate.NavigationRenderer` を追加しました。コレクションをまたいで、ホームや検索ページにも共通のサイドバーを表示できます。ヘッダー検索では入力欄の直下に候補のタイトルと抜粋を表示します。
- API リファレンスのナビゲーションを名前空間と型で分類しました。メンバーごとのページとパンくずから、階層をたどれます。
- MDX の保存済みテーマを初回描画前に復元し、高速遷移では共通のスタイルシートを保持して、表示のちらつきを抑えるようにしました。

- `PageLayoutContent.DocumentationChrome` と `DocumentationPageChrome` を追加しました。独自レイアウトで本文、パンくず、検索、言語・版のリンク、見出し、前後のページへのナビゲーションを個別に配置できます。既存の `Body` も引き続き利用できます。
- `DocumentationSearchScope.Site` を追加しました。共通のサイト索引から、現在の言語のページと、特定の言語に属さないページを検索できます。既定のコレクション単位の検索は変わりません。検索結果の抜粋と言語による絞り込みも改善しました。
- Docs の画面幅に応じたナビゲーションと文字組みを改善しました。狭い画面では目次を本文の前に配置し、空の目次は表示しません。API の言語リンクには実在する翻訳先を使います。
- Core と MDX の共通ブラウザー機能にコードブロックのコピーを追加しました。クリップボードを利用できない場合は、手動でコピーする方法を案内します。
- Docs と MDX のプロジェクトテンプレートを更新しました。英日ドキュメントサイトでサイト全体の検索、カテゴリの開閉、言語間の移動、導入を試せる具体例を整えました。

## 3.0.0

- Syntamark 2.0.0のruntime／Sourceペアを採用しました。既定の`lithosharp-markdown/1`は維持します。脚注と登録済みの型付きコンポーネントを使う場合は、`syntamark-docs/2`を明示的に選択してください。CommonMark／GFMへの完全準拠は主張していません。
- YamlDotNetとSkiaSharpへの依存を撤廃しました。YAML属性を`ContentName`と`ContentIgnore`へ置き換え、対応範囲を限定した厳密なYAML解析を使います。Coreは既存画像と指定された寸法を使い、任意の`LithoSharp.Images`で限定PNG処理を提供します。フォントによる文字描画やJPEG／WebP／AVIFのエンコードには対応しません。[破壊的変更と移行手順](docs/migration-3.0.ja.md)を確認してください。
- 明示的に取得したC#スキーマ、文書の意味制約、範囲を指定した参照ナビゲーションを編集支援へ接続しました。Markdownの名前変更プレビューと編集では、原稿が現在の内容と一致することを確認します。不完全なCatalog、動的参照、C#の呼び出し元は別途確認が必要です。入力中にサイトのコードは実行しません。
- 公開済み基準とのURL・アンカー比較、原稿の位置対応、信頼済みテストによる明示的なスニペット検証、原稿と翻訳のリビジョンに対応した翻訳レビュー記録を追加しました。ビルドだけでは公開基準や翻訳の承認を更新しません。
- ローカルの[OKF v0.2バンドルの検査・検証・Docs表示・原文を保持したエクスポート](docs/open-knowledge-format.ja.md)を追加しました。未知のメタデータと元のバイト列を保持します。未対応構文を適合済みとは判定せず、記載された検証記録だけで内容の正しさを保証しません。
- 明示的に有効化する[Agent Ready Markdown](docs/agent-ready.ja.md)、発見用リンク、JSON-LD、robotsの設定を追加しました。正規URLはHTMLのままです。自動変換できないページでは診断を出してMarkdownを省略し、Required指定では完全なMarkdownを用意できなければ公開を停止します。外部エージェントの利用や検索結果への表示は保証しません。
- 対応する変更でMDXの再ビルド範囲を絞り、検証を維持しながらMarkdownの解析結果と検証済みキャッシュを再利用します。性能は内容とキャッシュの状態に依存します。ブラウザー配信は限定した検証用サイトで確認しています。本番ホストの動作や、より広い互換性は別途確認が必要です。[既知の制約](docs/known-limitations.ja.md)も確認してください。
- NuGetの各パッケージとLanguage Serverの対象版を3.0.0、独立した版体系のVS Code拡張を0.5.0としました。

## 2.2.0

- 型付きコンテンツを`RenderDocs`で既存のDocs画面へ接続しました。コレクション、バージョン、言語ごとのナビゲーション、トピックカード、目次、前後リンクを使えます。Markdownの解析結果を再利用し、元のコンテンツIDをビルド中も保持します。
- Docsテンプレートとサンプルで、生成したCatalog、Binder、型付き参照を使うようにしました。テンプレートには2ページを含め、構造化診断を保持します。出力検査を明示的に有効にし、外部HTTPへ接続せずにErrorで失敗させます。
- 編集中の文書解析、プロジェクト情報、スキーマの検証範囲、明示的なbuild/checkの結果を区別しました。CLIのJSONを検証し、切り替え前のプロジェクトや古い入力に対する結果を現在の状態へ反映しないようにしました。
- 日英の診断案内、導入と移行のガイドと性能の参考値を追加しました。測定結果の適用範囲を示し、すべてのサイトが速くなるとは主張していません。
- NuGetの各パッケージを2.2.0、別途公開する拡張を0.4.0にそろえました。Syntamarkは検証済みの1.2.0 runtime／Sourceペアを維持しています。公開状況はそれぞれの配布先で確認してください。

## 2.1.3

- 解析不能の診断を`LSM013`へ分離し、既存のincludeファイル不足を示す`LSM011`との衝突を解消しました。既存の`LSM011`と`LSM012`の意味は維持しています。
- Syntamarkのライセンス通知と目的別の日英ドキュメント案内を追加し、NuGetに表示するREADMEのリンクを修正しました。

- Syntamarkの正式な1.2.0 runtime／Sourceペアを採用し、Markdownの構文情報、原文範囲、未対応構文候補を共通の解析経路へ接続しました。既定のprofileは`lithosharp-markdown/1`のままです。
- 本文キャッシュの識別にparserとruntimeのidentity、実際の解析条件を含め、異なる解析結果を再利用しないようにしました。
- Generatorとsplitterをheader専用の`ScanFrontMatter`へ接続しました。`frontmatter-scan/1`は閉じ区切り後の本文をheaderの上限に含めず、`Unknown`を不存在や確定した未閉鎖と区別します。
- 共有する解析情報から生成と編集の診断を構成し、入力や解析資源の上限による`LSM013` Errorでは出力の公開前に生成を停止するようにしました。警告は検証済みキャッシュを使う無変更ビルドでも保持します。
- MarkdownのアウトラインにSectionsの階層と範囲を使い、見出しへのジャンプ位置とセクション全体の範囲を分けました。拡張0.3.0はCoreとは別の公開系列です。
- 型付きDocsサンプルで、正常生成、`LSG006`、確定した参照矛盾の`LSA1402`、生成物のリンク検査を順に試せるようにしました。日本語のREADMEと関連ガイドにも検出段階と検証できない範囲を記載しました。

## 2.1.2

- Docsの設定とヘッダー検索の文言をJSONに変換した結果を、同じ生成処理内で再利用するようにしました。
- コンテンツの所有者を調べる処理とDocsの前後ページの位置を調べる処理で、それぞれ走査の繰り返しを減らしました。
- 描画済み本文のキャッシュを読み取る処理から、バイト列の余分なコピーを省きました。内容のハッシュ検証とUTF-8の厳密な読み取りは維持しています。
- 既存出力をコピーするときに、作成・アクセス・更新時刻を一度のメタデータ読み取りで取得するようにしました。出力の安全性の検査とメタデータの復元処理は維持しています。
- 公開APIと既定の並列度は変わりません。生成時間やメモリ使用量への影響は、サイトの内容やキャッシュの利用状況によって異なります。

## 2.1.1 — 2026-10-29

- テンプレートをブラッシュアップしました。Docsの長いサイト名を折り返し、ヘッダーの高さに合わせてモバイルメニューを配置するようにしました。
- DocsとBlogでヘッダー検索ボタンの操作範囲を広げました。公開APIとURLは変わりません。変更を反映するにはサイトを再生成し、独自CSSの表示を確認してください。

## 2.1.0

- 標準フッターに任意の注意書きと検証済みのリンクを追加できるようにしました。本文とリンクのラベルはHTMLとしてエスケープします。
- DocsにヘッダーのGET検索フォーム、概要リンクと操作を分けたトピックの開閉、ナビゲーションから生成するトピックカード、トップページの余白と開始リンクの設定を追加しました。既定の設定と公開URLは引き続き利用できます。
- `GeneratedSiteInspector.InspectAsync`と`check-output`を追加しました。生成済みのHTML、CSS、ローカルの参照先をその都度読み取り専用で検査します。出力の再生成や、現在の原稿との一致の保証は行いません。文字コード、ファイルの種類、対応環境の制約は[生成済み成果物の検査](docs/generated-output-checks.md)を参照してください。
- [Docsの設定と移行方法](docs/docs-template.md)を追加しました。HTMLの後処理を標準設定へ置き換える場合も、サイトに必要な注意書きとリンクは残してください。新しい設定を使うにはサイトを再生成し、独自CSSの表示を確認してください。

## 2.0.1 — 2026-10-25

- HTMLのエスケープ処理とtight listの描画で一時的な割り当てを減らしました。生成するHTML、改行、公開APIは変わりません。
- 描画時間への効果は内容に依存し、複雑な構文が混在する入力では遅くなる場合があります。
- ページ遷移で破棄したMDX islandのhydrationエラーを、現在のページのエラーとして報告しないようにしました。表示中のislandの不整合は引き続き報告します。この修正でブラウザー資産のファイル名が変わるため、MDXサイトを再生成してください。

## 2.0.0

- Markdownの共通基盤を独立したSyntamarkへ分離し、公開済みのSyntamark 1.0.0のruntimeとcompiler用sourceを同じ固定pairから利用する。
- Testingの`Document` getterを削除し、LithoSharp所有の読み取り専用HTML snapshot/queryへ置き換えた。これはソース・バイナリの非互換変更である。
- 登録済みAPIの確定した誤用、対応するHTML補間・URL、検証済みcatalogへの参照を検査する任意導入のAnalyzerを追加した。Unknownや未対応の範囲は完全な検証へ格上げしない。
- Toolに静的入力／信頼するcatalogの`preflight`と、既存Testing利用箇所を報告する`migrate testing --dry-run`を追加した。実行範囲と移行例は[2.0への移行案内](docs/migration-2.0.ja.md)を参照。

## 1.1.0 — 2026-10-07

- Editor検査をCLIと同一解析に統合した。opt-inのMarkdown互換助言（`LIT003`/`LIT004`/`LIT005`）、route候補付きproject対応snapshot、plugin読込・bundle・SSR実行なしのMDX解析専用sessionを追加した。
- 最小stdio言語serverとVS Code 0.1.0 shellを追加した。MSBuild評価なしのproject検出、限定workspace trust、構造化停止付きbuild/serve制御、debounce診断、symbols、実出力previewを持つ。
- Docusaurus移行に分類済みroute oracle、明示の正規化page set比較、component機能差分類を追加した。
- 非互換の公開signatureはない。Markdown互換は[文書化した範囲](docs/known-limitations.ja.md#markdown-の互換性)のままである。
  [1.1の機能と更新手順](docs/history/release-1.1.ja.md)を参照。

## 1.0.0

- 実行時の Markdig 依存を Litho Markdown コンパイラーへ置き換えました。HTML、見出し、リンク、画像、検索文字列を同じ解析結果から取得し、永続キャッシュは内容を検証して再利用します。
- 文書 inspection、workspace の snapshot、front matter schema、navigation の相互参照、構造化診断、バージョン付きの CLI・serve 出力を安定契約として追加しました。
- Docusaurus の移行分析、別ディレクトリへの変換、route 比較、元文書の fingerprint を持つ修正候補を追加しました。移行時に設定コードを実行せず、未対応の構文は文書化した手順で対応します。
- MDX の対応コンポーネントを追加し、`mdx-code-block` の処理後も診断の元行番号を保つようにしました。
- inspection、schema、navigation の snapshot を書き換えから保護し、目次の二重エンコードとリンク経由の移行先検証を修正しました。

既存の公開シグネチャは維持しています。Markdown の互換性は[記載した範囲](docs/known-limitations.ja.md#markdown-の互換性)に限られ、脚注や定義リストなど一部の Markdig 拡張には対応していません。更新後は再生成し、コンテンツの警告を確認してください。[Docusaurus 移行手順](docs/docusaurus-migration.ja.md)と[Tooling 互換方針](docs/cli.ja.md#構造化出力と-1x-の互換性)も参照してください。

## 0.3.1 — 2026-09-09

- 標準のDocs・Blogのレイアウト、書体、余白、画面幅に応じたナビゲーションを刷新しました。
- OS設定と保存済みの選択に対応するライト・ダーク配色を追加しました。
  `SiteThemeOptions.EnableThemeSwitching` は既定で `true` です。`false` にすると
  ボタンと設定の保存・復元処理を省き、ライト配色に固定します。
  `AdditionalCss` によるダーク固定も可能です。
- 本文へのスキップリンク、フォーカス表示、Escキーの処理、JavaScript無効時のナビゲーションを改善しました。
- 共通のNuGetアイコンを更新し、READMEにサンプルサイトの画像を追加しました。

既存の公開署名とURLは維持します。生成するHTML・CSS・JavaScriptは変わるため、
再生成後に独自CSSの表示を確認してください。[テーマの設定](docs/layout-css-contract.md#theme-switching--テーマ切り替え)も参照してください。

## 0.3.0 — 2026-09-08

### 追加

- 型付きMarkdown、YAML、JSON、CSV collection、route、reference、schema、source generationとbuild診断。
- 依存graph、永続cache、invalidation report、artifact ownership、stagingを使う出力transaction、
  品質検査、redirect、fingerprint付きasset。
- 任意の画像変換、.NET Testing API、CLI/site factory、Docs・Blog・空のC# layout・MDXの4種類のtemplate。
- 任意のMDX 3とReact。生成時HTML、page hydration、明示islandとselectiveな起動戦略。
- versioned・多言語Docs、複数collection、Blog/Pages、local search、対応範囲内のDocusaurus alias、
  XML/OpenAPIのreference pageと正確なxref。
- progressive browser navigation、任意のoffline機能、sandbox内のlive code、同意に基づくanalytics。

### 変更

- 公開条件を従来の投稿にも適用し、renderと派生成果物の生成前に除外します。出力routeとownershipの検証を強化しました。
- 欠落したsocial imageへのmetadataを出さなくなりました。テキスト出力の正規化と内容に基づく
  search fingerprintにより再現性を改善しました。
- CoreにAngleSharp 1.7.3を追加しました。`LithoSharp`に加えて任意の6 package IDを提供します。
  既存Markdown applicationでの採用は必須ではありません。

### 互換性と移行

0.2.0からの更新では、非互換な公開署名とobsolete警告の追加はありません。
以前は無視していた公開条件のkey、危険なbase URL、診断文言の厳密な比較には挙動の変更があります。
出力バイト列も変わります。rollbackを含む[0.2.0からの移行](docs/history/migration-0.3.ja.md)を確認してください。

0.3.0は.NET 10向けです。MDXだけはNode.js 24.13.0と明示restoreが必要で、lockfileは
MDX 3.1.1、React 19.2.4、esbuild 0.25.12を固定しています。今後の0.x minor releaseでは
公開APIが変わる可能性があります。信頼境界、大規模生成、browser検証範囲、AOT、AVIFの状況は
[既知の制約](docs/known-limitations.ja.md)を参照してください。

## 0.2.0

MarkdownのDocs・Blog出力、front matter、custom template、共通のsite customizationを提供する
公開済みCore packageです。0.3.0の互換性基準として引き続き利用できます。
