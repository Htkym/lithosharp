# API リファレンスを生成してコード例を検査する

[English](code-example-verification.md)

`lithosharp.json` に、信頼できる .NET プロジェクトまたは XML 形式のソリューションを指定します。ビルドでは .NET SDK と Roslyn を使います。プロジェクトのビルド処理も実行されるため、信頼できるものだけを指定してください。

```json
{
  "site": { "title": "Reader guide", "baseUrl": "https://example.org/guide/" },
  "api": { "projects": ["../Reader/Reader.csproj"] }
}
```

## ガイドと API を関連付ける

`Reader.Document` は公開型で、引数なしのコンストラクターと `Title` プロパティを持つものとします。次の原稿を `content/` の下に置きます。

````markdown
---
title: Read a document
sharpdeps:
  symbols: ["Reader.Document"]
---
# Read a document

```csharp verify
var document = new Reader.Document();
System.Console.WriteLine(document.Title);
```
````

ビルド時に `sharpdeps.symbols` の値を対象プロジェクトの宣言と照合します。ガイドには関連する API へのリンクが、API ページにはその使い方を説明するガイドへのリンクが表示されます。インラインコード内のシンボルが一意に決まる場合も関連付けられます。オーバーロードを区別するときは完全なドキュメント ID を使います。

メソッドのオーバーロードは 1 ページにまとまり、それぞれのシグネチャにアンカーが付きます。型、null 許容情報、ジェネリック制約は Roslyn から、説明や継承された文書は XML コメントから取得します。ソースへのリンクを生成するにはファイルと Git のリビジョンを特定できる必要があります。

## コードブロックをコンパイルする

`csharp verify` のコードフェンスは、選択した参照を使ってメモリ上でコンパイルします。コンパイル診断は Markdown 内の位置を示します。ビルド時に通常の `csharp` フェンスで行うのはコードの表示だけです。コンパイル時にはコード例の実行や動作確認を行いません。

既存のコードを取り込む場合は、本文を空にしたコードフェンスで、記事からの相対パスを指定します。

````markdown
```csharp verify file="../examples/ReaderExample.cs" region="ReadDocument"
```
````

取り込みが許可された C# ファイル内で、内容が単独でコンパイルできる領域を 1 つ指定します。[公式サイトのコード例](../site/examples/ja/typed-content.md)と[動作を確認するテスト](../site/checks/ExampleTests.cs)も参照してください。

## API の変更が影響するコード例を調べる

シグネチャを変更した後はビルドを実行します。宣言を削除すると、シンボルへのリンクや検査対象のコード例が無効になる場合があります。API ページに表示されるガイドへのリンクとコンパイル診断を確認し、実行時の動作をテストします。

## コード例がコンパイルされるか確かめる

例を複製して `document.Title` を存在しないメンバーに変え、ガイドのディレクトリで `lithosharp build --dry-run` を実行します。エラーが原稿のコードブロックを指すことを確認し、変更を戻して再度ビルドします。コードブロックではコンパイルを検査します。実行結果はテストプロジェクトで確かめてください。

## 信頼できるコード例を実行する

`lithosharp test-examples MyDocs --timeout-seconds 30 -c Release` は子プロセスでコード例を実行します。`--filter` で原稿のパスを絞れます。子プロセスからもファイルの読み書きやネットワーク通信ができるため、信頼できるコードだけを実行してください。

````markdown
```csharp verify run
Console.WriteLine(6 * 7); // => 42
```
````

期待出力のコメントがある例も `test-examples` の対象です。`test="Store.Tests.CartTotals"` を指定したフェンスでは対応するテストを起動します。テスト用の `.csproj` をコマンドに渡すか、`api.projects` に指定します。プロジェクトが複数ある場合は、末尾が `Tests.csproj` のプロジェクトを 1 つだけ含めます。出力の不一致やタイムアウトは、原稿のフェンス位置に `LSDOC301` として報告されます。ビルド、プレビュー、MCP のコンパイル検査ではコード例を実行しません。

## 移行ガイドを作成する

DLL や NuGet パッケージを基準にすると、`api.projects` で指定したプロジェクトと比較します。OpenAPI 3.0 または 3.1 の JSON を基準にすると、比較先は `api.openapi` になります。比較先を変えるには `--current` で同じ種類の入力を指定します。

```sh
lithosharp api-diff MyDocs --baseline previous.nupkg --format markdown
lithosharp api-diff MyDocs --baseline previous.json --format json --fail-on-breaking
```

JSON 出力の `changes` に API の変更が並びます。`impacts` の各項目には、`id`、変更の種類を表す `kind`、ガイドや公開対象の [OKF ノート](open-knowledge-format.ja.md)内の位置を示す `path`、`line`、`column` が入ります。`sharpdeps.symbols`、インラインコード、公開 API へのリンクを確認してください。OpenAPI のページには[操作やスキーマの ID](cli.ja.md#openapi-リファレンスを公開する)を使います。

.NET の比較では、検証対象の C# フェンスも調べます。表示位置には YAML ヘッダーの行数やフェンス内の字下げが反映されます。別ファイルからコードを読み込む場合は、読み込み元を指定したフェンスの位置が表示されます。

`--fail-on-breaking` を付けると、`removed`、`signature`、`visibility` のいずれかの変更を受ける参照が原稿に残っている場合に終了コード 1 を返します。参照のない破壊的変更も `changes` に表示されますが、この条件では失敗しません。

## ブラウザーでスクリプトを使わずに行を強調する

たとえば `csharp {1,4-6}` と指定すると、1 行目と 4〜6 行目を強調します。ビルド時に C#、JSON、YAML、シェル、PowerShell、TypeScript、JavaScript、XML、HTML のトークンに CSS クラスを付けます。コピーしたコードや Markdown ミラーに強調表示用のタグは入りません。
