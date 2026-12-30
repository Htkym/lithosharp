# VS Code で LithoSharp を使う

[English](https://github.com/Htkym/lithosharp/blob/main/extensions/lithosharp-vscode/README.md)

VS Code で LithoSharp サイトをビルドし、プレビューできます。見出しや参照先への移動、Markdown のメタデータ補完、Markdown や MDX の診断と修正を支援します。

**MCP と Skills over MCP** を使って、信頼したプロジェクトに AI アシスタントを接続できます。拡張機能がサーバーの設定を提供し、LithoSharp.Tool 6.3.0 が検索ツールと `lithosharp-query` スキルを提供します。

このガイドは拡張機能 0.8.1 と Core/Tool 6.3.0 を対象とします。Tool はサイトと同じバージョンを使います。拡張機能と NuGet パッケージにはそれぞれ独自のバージョンがあります。利用できる機能は、選択した Tool の capability で確認してください。

## preflightとcapability

`LithoSharp: Preflight` はtrusted workspaceで明示実行するコマンドです。選択中のCLIから互換capability reportを取得し、実際に通知された **Static inputs**（保存済みのactive Markdown/MDXファイルだけ）または **Trusted project catalog**（コンパイルと信頼したfactory/catalogの実行）を選びます。公開済みCore/Tool 1.1を含め、対応capabilityがない場合は理由を表示して実行しません。既存のBuild、Inspect、live診断は維持します。バージョンだけでpreflightが有効になることはなく、この明示的なファイル操作の前に未保存の編集を保存する必要があります。preflightでは描画・公開を行わず、成功したsnapshotを将来の描画許可には使いません。

OutputではLanguage Server同梱CoreとprojectのCore参照を区別します。initializeだけではproject capabilityを取得しません。MDX workerの利用可否は実際の解析後に通知し、利用不能時もMarkdown診断を維持して `LithoSharp: Restore MDX Worker` を案内します。Restore・Restart後には開いているbufferを再送します。C#診断とCodeFixは既存のRoslyn hostが担当し、この拡張機能は第2のC#サーバーや `LSA1402`/`LSA1403`、FixAllを実装しません。

## インストールと使い方

公開済みの拡張機能のバージョンはMarketplaceで確認してください。

[MarketplaceのLithoSharp for VS Code](https://marketplace.visualstudio.com/items?itemName=htkym.lithosharp)をインストールするか、次のコマンドを実行してください。

```sh
code --install-extension htkym.lithosharp
```

必要な環境は次のとおりです。

- VS Code `^1.139.0`。
- LithoSharp.Tool 6 を PATH かツールマニフェストに登録するか、`lithosharp.cliPath` で指定します。拡張機能は `lithosharp lsp` を起動します。C# を使うサイトでは対象フレームワークに対応する SDK も必要です。
- MDXの解析にはNode.js 24.13.0が必要です。Markdownだけの診断にはNode.jsは不要です。

[Quick Start](https://github.com/Htkym/lithosharp/blob/main/docs/quickstart.ja.md)でサイトを作成し、そのフォルダーをVS Codeで開いてください。コードを信頼できる場合はワークスペースを信頼し、`LithoSharp: Select Project`、`LithoSharp: Build`、`LithoSharp: Open Preview`の順に実行してください。
MDXの診断には`LithoSharp: Restore MDX Worker`で同梱ワーカーの依存関係も復元してください。

## プロジェクト選択とコマンド

- `lithosharp.json`、`*.csproj`の参照、ツールマニフェスト、中央パッケージ設定などの静的ファイルからプロジェクトを検出します。検出のためにMSBuildを評価しません。
- `LithoSharp: Select Project`でプロジェクトを選択します。複数のフォルダーを開いた場合も選択をフォルダーごとに保持し、同名のプロジェクトを区別します。
- `LithoSharp: Build`でサイトをビルドして検証します。`LithoSharp: Validate Without Publishing` は `build --dry-run` で検証します。`LithoSharp: Inspect Site`でCLIの検査結果を表示します。
- `LithoSharp: Start Server`と`LithoSharp: Stop Server`で選択したプロジェクトの開発サーバーを操作します。サーバーはプロジェクトごとに管理され、ほかのプロジェクトのプロセスは停止しません。
- 選択したCLIは出力チャネルで確認できます。ステータスバーには選択したプロジェクトと解析・明示操作・配信の短い状態を表示します。

## 検査状態と診断の説明

ステータスバーをクリックするか、`LithoSharp: Show Inspection Status`を実行すると、Outputで詳細を確認し、次に実行する操作を選べます。ホバーでは次の四つを分けて表示します。

- 現在の文書の解析状態。現在のMarkdownまたはMDXのバージョンについて、未解析、待機中、解析完了、解析不能を示します。解析完了は診断がないことや公開できることを意味しません。
- プロジェクト情報。未取得、取得済み、更新が必要な状態と、文書の解決状態、適用したcontextの識別情報を示します。InspectまたはBuildでcontextを取得します。取得日時だけでは、すべての入力が最新と一致することは保証できません。
- スキーマの検査可能範囲。組み込み型へのバインド、取得済みの生成スキーマによる静的検査、独自型はBuildで確認、範囲不明のいずれかを、実際の解析経路から通知します。スキーマ名だけではバインドの対応や成功を判断しません。MDXにMarkdownのバインド範囲を引き継ぐこともありません。
- 最後の明示操作。コマンド、対象、日時、終了状態を示します。Preflightでは通知された段階、Partialの範囲、必要な後続検査の情報を保持します。

編集、文書の開き直し、改名、プロジェクトの切り替え、サーバーの再起動で、古い文書状態を失効させます。プロジェクト入力の変更を検知した場合は、contextを更新が必要な状態にし、編集時の検査から取り下げます。検知していない入力まで最新とは保証しません。表示を更新するためだけにfactoryやビルドを実行することはありません。

プロジェクトの入力が未保存の場合は、ディスク上のファイルに対するBuildやInspectが成功しても、contextを取得せず、更新が必要と表示します。取得済みのcontextも編集時の検査から取り下げます。contextを取得するには、未保存の入力を保存してから再実行してください。拡張機能が編集中の内容を自動保存することはありません。

CLIの応答は対応するschema majorと必須項目の型を確認します。プロセスの終了コード、envelopeの`success`、`exitCode`が一致した場合だけ成功と表示します。失敗、中断、不正な応答、非対応schema、結果の矛盾を区別し、取得できた診断と元の構造化された詳細をOutputに残します。遅れて完了した別プロジェクトの結果で、選択中の状態を上書きしません。

登録済みのProblemsの診断コードから、[診断リファレンス](https://github.com/Htkym/lithosharp/blob/main/docs/diagnostics.ja.md)を開けます。検出する段階、修正箇所、残る検査を確認してください。未登録のコードは通常のコード表示を保ちます。GeneratorとAnalyzerの診断は既存のhostが担当し、拡張側へ複製しません。

## 編集支援とプレビュー

Markdown/MDXの診断には元のIDを表示します。既定では変更範囲を UTF-16 の位置でただちに送り、古い診断結果を破棄します。言語サーバーがワークスペース内の原稿の見出しを索引化し、変更に応じて参照元の診断も更新します。見出しはアウトラインに表示されます。入力時にサイト全体のビルド、SSR、利用者のモジュールの実行は行いません。

Markdownのアウトラインは同じ解析snapshotの見出しと`MarkdownSections`を使います。`selectionRange`はジャンプ先の見出し、`range`はそのセクション全体の範囲を示し、階層もセクション情報に従います。セクション情報が取得できない場合は、分かっている見出しの範囲だけを使います。これはMarkdownの経路の説明です。MDXの見出しにも同じセクション範囲を保証するものではありません。

解析の利用可否は診断とは別の状態として通知します。`LSM013`は入力や解析資源の上限などで解析を完了できなかったことを示します。エディター入力の上限は8 Mi UTF-16コード単位です。診断が空でも、状態が`unavailable`なら検証済みとは扱えません。`NoContext`ではプロジェクトのスキーマやルートを検査できず、`Partial`では取得できた情報だけが使えます。取得済みの生成スキーマがある場合は、項目名、必須値、enum、入れ子の構造を静的に検査します。入力時に利用者のconstructor、setter、factoryを実行しません。独自のバインド処理はコンパイラーとサイトビルドで検証します。既知のMarkdown本文を編集した場合は静的スキーマと入力区分を保持し、ルートと意味制約の情報は明示的な再取得まで失効させます。診断位置への移動やアウトラインは、サイト全体のビルドによる検証を置き換えません。

`LithoSharp: Open Preview`、`LithoSharp: Refresh Preview`、`LithoSharp: Open in Browser`で配信中のサイトを表示します。プレビューの経路はサイトの検査結果から取得します。不明な文書、下書き、未ビルドの文書には理由を表示します。更新が失敗した場合は、最後の成功結果であることを明示して表示を残します。プレビューのために起動したサーバーは、最後のプレビューパネルを閉じると停止します。`LithoSharp: Start Server`で起動したサーバーは引き続き動作します。

プレビューは保存・ビルド済みの文書が対象で、未保存の内容には対応していません。MDXワーカーはTypeScriptを変換しますが、型検査は行いません。

## 参照と適用条件付きの変更

Markdownの文書、見出し、xrefを解決する前に、InspectまたはBuildでプロジェクト情報を明示的に取得します。
定義への移動と参照検索には、選択したcollection、バージョン、言語を使います。
一つの原稿が複数のvariantに属する場合は対象を選択します。不完全なカタログは完全とは扱いません。

`LithoSharp: Preview Markdown Rename`は、変更案と手動確認が必要な範囲をOutputに表示します。
`LithoSharp: Rename Markdown References`では、確認後に文書のバージョン、原文のハッシュ、変更箇所の文字列、
現在のプロジェクト情報を照合し、テキストだけのワークスペース変更をまとめて適用します。
対象は静的に解決できたMarkdownの参照です。C#、生成C#、動的なMDXは別途確認してください。
[C#の参照プレビュー](https://github.com/Htkym/lithosharp/blob/main/docs/csharp-reference-rename.ja.md)も参照してください。

F2 でも専用コマンドと同じ手順で変更案を確認します。対象の文書が途中で変わった場合、変更は適用しません。Explorer でファイルを移動する場合は変更案を確認し、移動後にプロジェクト情報を再取得してください。

## 日本語の Markdown を校正する

`lithosharp.yomiyasuScript` に `yomiyasu_lint.py` の絶対パスを設定し、`lithosharp.pythonExecutable` で Python の実行ファイルを指定します。
`LithoSharp: Restart Language Server` で言語サーバーを再起動してから、`LithoSharp: Proofread with Yomiyasu` を実行します。
指摘箇所でクイックフィックスを開くと、原稿の該当箇所を一意に特定でき、校正時から変更がない場合に修正案を適用できます。
曖昧な箇所や文字参照の変換を伴う箇所は手動で確認してください。入力のたびに校正スクリプトが動くことはありません。
CI では `lithosharp proofread guide.md --python python --yomiyasu /path/to/yomiyasu_lint.py --format sarif` で結果を取得できます。

MDX preflightでは`lithosharp.nodeExecutable`をCLIの`--node-executable`へ渡し、live解析と同じ指定Nodeを使います。待機中のcapability probeは再実行、workspace・設定の変更、拡張終了で中止し、そのprobeが所有するプロセスツリーを停止します。

## ワークスペースの信頼

未信頼のワークスペースでもプロジェクトを検出できます。ビルド、配信、言語サーバーの起動、ワーカーの依存関係のインストールには信頼が必要です。ワークスペースで指定した実行ファイルのパスは、信頼するまで使用しません。この拡張機能はテレメトリーを収集しません。

## 設定

| 設定 | 用途 |
| --- | --- |
| `lithosharp.cliPath` | CLIの実行ファイル。空の場合はプロジェクト内のdotnet tool、次にグローバルのPATHから解決します。 |
| `lithosharp.projectPath` | 選択したプロジェクトファイル。 |
| `lithosharp.languageServerPath` | 言語サーバーの実行ファイルまたはDLL。空の場合は `lithosharp lsp` を起動します。 |
| `lithosharp.workerDirectory` | MDXワーカーのディレクトリ。空の場合は拡張機能の専用ストレージを使います。変更後は`LithoSharp: Restart Language Server`が必要です。 |
| `lithosharp.nodeExecutable` | MDX解析とWindowsでのワーカー復元に使うNode.js実行ファイル。空の場合は既定の実行環境を使います。変更後は`LithoSharp: Restart Language Server`が必要です。 |
| `lithosharp.diagnosticDebounceMs` | 診断の待ち時間。単位はミリ秒、既定は 0、範囲は 0〜1000 です。 |

## 問題が起きたとき

- 診断が出ない場合は、LithoSharp の出力チャネルとワークスペースの信頼設定を確認してください。選択した CLI が `lsp` を使えることも確認してください。サーバーやワーカーの設定を変更した後は、`LithoSharp: Restart Language Server` を実行してください。
- MDXの診断が使えない場合はNode.js 24.13.0を確認し、`LithoSharp: Restore MDX Worker`を実行してください。復元前でもMarkdownの診断は動作します。
- サイトをビルドまたは配信できない場合は、サイトに対応する SDK と Tool をインストールし、選択したプロジェクトと CLI のパスを出力チャネルで確認してください。
- プレビューを開けない場合は文書をビルドし、経路、下書き設定、サーバーの出力を確認してください。

Markdownの対応範囲、コード実行の境界、対応する環境は[既知の制約](https://github.com/Htkym/lithosharp/blob/main/docs/known-limitations.ja.md)を参照してください。

## 既存のワークスペースを v6 に移行する

ワークスペースの端末で `lithosharp --version` を実行します。`.tools` に導入した場合は、`lithosharp.cliPath` に実行ファイルのパスを指定します。言語サーバーを再起動して、リンクでつながった Markdown を 2 件開きます。参照先の見出しを変更するとリンク元に診断が表示され、変更を取り消すと診断が消えることを確認してください。

## MCP クライアントを接続する

VS Code で信頼したワークスペースに LithoSharp プロジェクトが見つかると、拡張機能はそのプロジェクト用のローカル MCP サーバーを登録します。複数ある場合は **LithoSharp: Select Project** で選べます。**LithoSharp: Copy MCP Server Configuration** を実行すると、設定の JSON がクリップボードに入ります。必要に応じて `servers` の項目を `.vscode/mcp.json` に追加します。信頼していないワークスペースでは、サーバーの登録も設定のコピーもできません。

この設定では `verify_csharp_snippet` は無効です。プロジェクトをビルドすると、ビルドターゲット、C# ファクトリや MDX のコードが実行されることがあります。生成済みのサイトだけを読み取るには、クライアントから `lithosharp mcp Guide/dist` を起動します。[MCP の利用手順](https://github.com/Htkym/lithosharp/blob/main/docs/agent-ready.ja.md)もご覧ください。

該当する節を探し、出典の URL を添えるようアシスタントに頼んでみましょう。Skills over MCP に対応したクライアントは `lithosharp-query` を読み込めます。ほかの MCP クライアントでも `search_docs` と `get_section` を直接呼び出せます。
