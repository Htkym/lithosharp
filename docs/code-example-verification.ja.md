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

`csharp verify` のコードフェンスは、選択した参照を使ってメモリ上でコンパイルします。コンパイル診断は Markdown 内の位置を示します。通常の `csharp` フェンスではコードを表示するだけです。コンパイル時にはコード例の実行や動作確認を行いません。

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
