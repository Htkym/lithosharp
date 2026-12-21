param(
    [Parameter(Mandatory)][string]$Root,
    [ValidateRange(2, 10000)][int]$Count = 45
)
$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $Root) { throw "Choose a new fixture directory: $Root" }
[string[]]$inputFiles = Get-ChildItem "$PSScriptRoot/../docs" -Recurse -File -Filter '*.ja.md' |
    ForEach-Object { $_.FullName.Replace('\', '/') }
[Array]::Sort($inputFiles, [StringComparer]::Ordinal)
$paragraphs = @(
    foreach ($file in $inputFiles) {
        foreach ($line in [IO.File]::ReadLines($file)) {
            if ($line.Length -ge 40 -and $line -match '[ぁ-ん]' -and $line -notmatch '^\s*[#|<>]') {
                $line -replace '[\[\]<>*_~\\]|^[-+> ]+', '' -replace '\x60', ''
            }
        }
    }
)
if ($paragraphs.Count -lt 20) { throw 'The Japanese documentation corpus is missing.' }
$content = Join-Path $Root 'content/guide'
New-Item -ItemType Directory -Path $content -Force | Out-Null
$config = [ordered]@{
    site = [ordered]@{ title = '配信ガイド'; baseUrl = 'https://guide.example.org/'; language = 'ja'; timeZone = 'Asia/Tokyo' }
    template = [ordered]@{ compactHome = $true; showTopicCards = $true; collapseTopics = $true; enableHeaderSearch = $true }
    footer = '配信管理チーム'
} | ConvertTo-Json
[IO.File]::WriteAllText((Join-Path $Root 'lithosharp.json'), $config.ReplaceLineEndings("`n") + "`n")
$index = 0
for ($page = 1; $page -le $Count; $page++) {
    $title = "配信画面の設定 $page"
    $next = $page % $Count + 1
    $text = [Text.StringBuilder]::new()
    [void]$text.AppendLine("---`ntitle: $title`n---`n# $title`n")
    [void]$text.AppendLine("## 操作手順`n`n[次の設定](./$next.md#操作手順)`n")
    if ($page -eq 1) { [void]$text.AppendLine("## レイアウトを作る {#layout}`n`n配信先を選び、画面を新規作成します。`n") }
    if ($page -eq 2) { [void]$text.AppendLine("## CSV ファイルの一括登録 {#csv}`n`nC# と .NET の @page に --filter-class を指定します。`n") }
    foreach ($section in '準備', '設定', '保存', '確認') {
        [void]$text.AppendLine("### $section`n")
        $start = $text.Length
        while ($text.Length - $start -lt 930) {
            [void]$text.Append($paragraphs[$index++ % $paragraphs.Count]).Append("`n`n")
        }
    }
    [IO.File]::WriteAllText((Join-Path $content "$page.md"), $text.ToString().ReplaceLineEndings("`n"))
}
Get-ChildItem $content -Filter '*.md' | Measure-Object Length -Sum | Select-Object Count, Sum
