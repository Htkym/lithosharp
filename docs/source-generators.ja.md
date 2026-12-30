# 静的コンテンツのソースジェネレーター

[English](source-generators.md)

`LithoSharp` パッケージには C# のソースジェネレーターとアナライザーが含まれます。コレクションを宣言すると Markdown 入力のカタログ、参照、バインダーを生成できます。

## パッケージの設定

次の内容を `Guide.csproj` に保存します。[ファクトリとサンプル記事](typed-markdown-collections.ja.md)を追加し、`dotnet build Guide.csproj` を実行します。

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="LithoSharp" Version="6.3.0" />
    <AdditionalFiles Include="guides/**/*.md">
      <LithoSharpCollection>guides</LithoSharpCollection>
      <LithoSharpId>$([System.String]::Copy('%(RecursiveDir)%(Filename)%(Extension)').Replace('\', '/'))</LithoSharpId>
      <LithoSharpRoute>$([System.String]::Copy('guide/%(RecursiveDir)%(Filename)/').Replace('\', '/'))</LithoSharpRoute>
    </AdditionalFiles>
  </ItemGroup>
</Project>
```

## 宣言と入力

部分クラスに `StaticContentCollection` を付けます。コレクション ID は `LithoSharpCollection` と一致させます。`InputRoot` の基準はプロジェクトのディレクトリです。`LithoSharpId` には原稿の相対パスと拡張子を含め、公開先の区切りにはスラッシュを使います。

## 生成 API

生成された `Catalog` で宣言済みの公開先を確認し、`Binder` で入力項目を変換します。`Entries` には個々の入力を C# から参照するためのメンバーが生成されます。名前を変更した後は再ビルドし、Markdown リンクと C# の呼び出し元を確認してください。

コレクションと関係のない C# の編集では、検証済みの Markdown カタログを再利用します。フィールドの型、入力ファイル、メタデータの変更時には再検証することがあります。`EmitStaticSiteManifest = true` を指定した場合はコンパイル内容のフィンガープリントも更新します。生成型には `GeneratedCode` と `EditorBrowsable(Never)` が付きます。生成されたメンバーは引き続き直接参照できます。

## 入力集合の検証と入力プロファイル

カタログが示すのはコンパイラーへ渡した入力です。コンパイル後に追加したファイルがビルド対象に入っていたかは判定できません。プロジェクトで指定するファイルのパターンと、実行時の探索場所を揃えます。OKF の概念を対象にする場合は、適切な入力プロファイルを選びます。

## 診断と動的コンテンツ

ヘッダーの構造が不正な場合は `LSG005`、値がモデルの型に合わない場合は `LSG006` が報告されることがあります。動的に用意される入力は実行時にも検査します。[診断一覧](diagnostics.ja.md)と[アナライザーのガイド](../src/LithoSharp.Analyzers/README.ja.md)を参照してください。

## 生成した一覧に記事がないとき

原稿のパスをコレクションのルートとプロジェクトの `AdditionalFiles` に照らして確認します。プロジェクトをビルドし、`LSG006` が出たら元の YAML を直します。項目が生成されたら[型付きコレクションの例](typed-markdown-collections.ja.md)で公開ルートを確認してください。
