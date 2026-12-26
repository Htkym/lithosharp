[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $PythonExecutable,
    [Parameter(Mandatory)][string] $LintScript,
    [string] $ToolPath,
    [string] $EvidenceDirectory
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'Invoke-ReleaseCli.ps1')
if (!(Test-Path -LiteralPath $LintScript -PathType Leaf)) { throw "Select the installed Yomiyasu lint script: $LintScript" }
if (!$EvidenceDirectory) { $EvidenceDirectory = Join-Path ([IO.Path]::GetTempPath()) ('pr23-' + [Guid]::NewGuid().ToString('N').Substring(0, 8)) }
$EvidenceDirectory = [IO.Path]::GetFullPath($EvidenceDirectory)
if ((Test-Path -LiteralPath $EvidenceDirectory) -and @(Get-ChildItem -LiteralPath $EvidenceDirectory -Force).Count -ne 0) {
    throw 'Proofreading acceptance requires a new or empty evidence directory.'
}
$null = New-Item -ItemType Directory -Path $EvidenceDirectory -Force
$source = Join-Path $EvidenceDirectory 'guide.md'
$raw = [char]0xfeff + [string]::Join("`r`n", @('---', 'title: Hidden metadata', '---', '# 見出し😀', '',
    '本文と System.String を使います。', '', '```text', '隠す😀', '```', ''))
[IO.File]::WriteAllBytes($source, [Text.Encoding]::UTF8.GetBytes($raw))
$before = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
$sequence = 0

function Invoke-Proofread([string[]] $Arguments, [int] $ExpectedExit, [string] $Format = 'json') {
    $script:sequence++
    $params = @('proofread') + $Arguments + @('--format', $Format)
    Invoke-LithoSharpReleaseCli -ToolPath $ToolPath -Arguments $params -ExpectedExit $ExpectedExit `
        -Evidence (Join-Path $EvidenceDirectory $script:sequence)
}

$options = @('--python', $PythonExecutable, '--yomiyasu', ([IO.Path]::GetFullPath($LintScript)),
    '--profile', 'syntamark/4', '--protect', 'System.String')
$result = Invoke-Proofread (@($source) + $options + @('--preview', '0:3:1', '--replacement', '絵')) 0
if (!$result.hasSyntax -or !$result.isComplete -or $result.state -ne 'Complete' -or !$result.wasRun -or !$result.toolVersion.StartsWith('3.')) { throw 'The actual supported Yomiyasu did not complete.' }
$emoji = @($result.diagnostics | Where-Object { $_.message.StartsWith('emoji_prohibited:') })
if ($emoji.Count -ne 1 -or $emoji[0].location.line -ne 4 -or $emoji[0].location.column -ne 6 -or
    $emoji[0].location.endColumn -ne 8 -or $emoji[0].mappingPrecision -ne 'Exact') {
    throw 'The emoji did not map exactly to its original BOM/CRLF heading, or included code reached lint.'
}
if (($result.segments.text -join '') -match 'System\.String|Hidden metadata|隠す' -or $result.exclusions.reason -notcontains 'protected-identifier') {
    throw 'Protected identifiers, metadata or code reached the proofreader.'
}
if (!$result.preview.canApply -or $result.preview.originalText -ne '😀' -or $result.preview.replacement -ne '絵' -or $result.preview.mappingPrecision -ne 'Exact') {
    throw 'The explicitly selected code-point replacement did not produce an exact reviewable preview.'
}
$sarif = Invoke-Proofread (@($source) + $options) 0 'sarif'
$run = $sarif.runs[0]
$finding = @($run.results | Where-Object { $_.message.text.StartsWith('emoji_prohibited:') })
$replacement = $finding[0].fixes[0].artifactChanges[0].replacements[0]
if ($run.columnKind -ne 'utf16CodeUnits' -or $finding.Count -ne 1 -or
    $replacement.deletedRegion.startLine -ne 4 -or $replacement.deletedRegion.startColumn -ne 6 -or
    $replacement.deletedRegion.endColumn -ne 8 -or $replacement.insertedContent.text -cne '') {
    throw 'The SARIF fix does not remove precisely the selected emoji.'
}
if ((Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ne $before) { throw 'Proofreading or preview wrote the original source.' }
$ambiguous = Join-Path $EvidenceDirectory 'ambiguous.md'
[IO.File]::WriteAllText($ambiguous, '# 見出し😀と😀')
$report = Invoke-Proofread (@($ambiguous) + $options) 0 'sarif'
$ambiguousFindings = @($report.runs[0].results | Where-Object { $_.message.text.StartsWith('emoji_prohibited:') })
if ($ambiguousFindings.Count -eq 0 -or @($ambiguousFindings | Where-Object { $_.PSObject.Properties.Name -contains 'fixes' }).Count) {
    throw 'Ambiguous emoji findings must remain visible without proposing a source edit.'
}
$codeOnly = Join-Path $EvidenceDirectory 'code.md'
[IO.File]::WriteAllText($codeOnly, '```text' + "`nnot prose`n" + '```' + "`n")
$notRun = Invoke-Proofread @($codeOnly, '--python', 'missing-python', '--yomiyasu', (Join-Path $EvidenceDirectory 'missing.py')) 1
if ($notRun.wasRun -or $notRun.state -ne 'NotRun') { throw 'A document with no selected prose tried to execute a proofreader.' }
$repository = Join-Path $EvidenceDirectory 'repository'
$docs = Join-Path $repository 'docs'
$null = New-Item -ItemType Directory -Path (Join-Path $docs 'nested') -Force
$first = Join-Path $docs 'first.md'
$second = Join-Path $docs 'nested/日本語 file.md'
foreach ($file in $first, $second, (Join-Path $docs 'skip.txt'), (Join-Path $repository 'outside.md')) {
    [IO.File]::WriteAllText($file, '# 見出し😀')
}
git -C $repository init -q
if ($LASTEXITCODE) { throw 'Could not initialize the proofreading fixture.' }
git -C $repository add -- .
if ($LASTEXITCODE) { throw 'Could not index the proofreading fixture.' }
$tree = git -C $repository write-tree
if ($LASTEXITCODE) { throw 'Could not capture the proofreading baseline.' }
$batch = Invoke-Proofread (@($docs) + $options) 0
if ($batch.files.Count -ne 2 -or $batch.files.cacheHit -contains $true -or
    $batch.diagnostics.location.filePath -notcontains $first -or $batch.diagnostics.location.filePath -notcontains $second) {
    throw 'Identical prose must map to both source files without including unrelated paths.'
}
$cachedOptions = $options.Clone()
$cachedOptions[1] = 'missing-python'
$cached = Invoke-Proofread (@($docs) + $cachedOptions) 0 'sarif'
if ($cached.runs.Count -ne 1 -or $cached.runs[0].results.Count -ne $batch.diagnostics.Count) {
    throw 'The cached SARIF run must include both files without launching Python.'
}
foreach ($file in $second, (Join-Path $docs 'skip.txt'), (Join-Path $repository 'outside.md')) {
    [IO.File]::WriteAllText($file, '# 新しい見出し😀')
}
$diff = Invoke-Proofread (@($docs, '--git-diff', $tree) + $options) 0
if ($diff.files.Count -ne 1 -or $diff.files[0].sourceId -cne $second -or $diff.files[0].cacheHit) {
    throw 'The Git diff must select only changed Markdown under the requested directory.'
}
$protected = Invoke-Proofread (@($docs, '--protect', '見出し') + $options) 0
if ($protected.files.cacheHit -contains $true) { throw 'Protected terms must invalidate the proofreading cache.' }
Write-Host "Actual Yomiyasu mapping, preview, cache and Git diff checks passed. Evidence: $EvidenceDirectory"
