[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $CiWorkflow,
    [string] $ReleaseTag,
    [switch] $RequireTag
)

$ErrorActionPreference = 'Stop'
if ($env:DEFAULT_BRANCH -ne 'main') { throw 'Release source must be the actual default main branch.' }
if ($RequireTag) {
    if ([string]::IsNullOrWhiteSpace($ReleaseTag)) { throw 'Select an existing release tag.' }
    if ($env:GITHUB_EVENT_NAME -notin @('push', 'workflow_dispatch') -or
        $env:GITHUB_REF -cne "refs/tags/$ReleaseTag") {
        throw 'Publication must run from the matching release tag.'
    }
} elseif ($env:GITHUB_EVENT_NAME -ne 'workflow_dispatch' -or $env:GITHUB_REF -ne 'refs/heads/main') {
    throw 'Release preparation must be dispatched from the actual default main branch.'
}
$head = git rev-parse HEAD
if ($LASTEXITCODE -ne 0 -or $head -ne $env:GITHUB_SHA) { throw 'Checkout does not match the dispatch SHA.' }
git fetch --no-tags origin main
if ($LASTEXITCODE -ne 0) { throw 'Could not read the current main branch.' }
$main = git rev-parse FETCH_HEAD
if ($LASTEXITCODE -ne 0 -or $main -ne $head) { throw 'Main advanced; select and verify the current main commit.' }

if ($ReleaseTag) {
    git check-ref-format "refs/tags/$ReleaseTag"
    if ($LASTEXITCODE -ne 0) { throw 'Invalid release tag.' }
    $tag = git rev-parse --verify "refs/tags/$ReleaseTag^{commit}"
    if ($LASTEXITCODE -ne 0 -or $tag -ne $head) { throw 'Release tag and current main SHA must be identical.' }
    $remoteTag = @(git ls-remote --exit-code origin "refs/tags/$ReleaseTag" "refs/tags/$ReleaseTag^{}")
    if ($LASTEXITCODE -ne 0) { throw 'Release tag is missing from origin.' }
    $peeled = @($remoteTag | Where-Object { $_.EndsWith('^{}') })
    $remoteSha = (($peeled + $remoteTag)[0] -split '\s+')[0]
    if ($remoteSha -ne $head) { throw 'Remote release tag does not match current main.' }
}

$json = gh api --method GET --paginate --slurp "repos/$env:GITHUB_REPOSITORY/actions/workflows/$CiWorkflow/runs" `
    -f branch=main -f "head_sha=$head" -f event=push -f per_page=100
if ($LASTEXITCODE -ne 0) { throw 'Could not read normal main CI results.' }
$pages = ($json -join "`n") | ConvertFrom-Json
$runs = @($pages | ForEach-Object { $_.workflow_runs } | Where-Object {
    $_.head_sha -eq $head -and $_.head_branch -eq 'main' -and $_.event -eq 'push' -and
    $_.path -eq ".github/workflows/$CiWorkflow"
} | Sort-Object id -Descending)
if (!$runs.Count -or $runs[0].status -ne 'completed' -or $runs[0].conclusion -ne 'success') {
    throw 'The latest normal push CI for this exact main SHA must pass before release operations.'
}

$run = $runs[0]
if (!$run.run_attempt -or !$run.created_at) { throw 'Main CI is missing the attempt number or creation time.' }
$inventory = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'linux-ci-release-inventory.json') -Raw | ConvertFrom-Json
if ($inventory.runnerPolicy -cne 'linux-only' -or !$inventory.allowedRunnerLabels.Count -or
    !$inventory.requiredJobs.Count -or $inventory.maxSeconds -le 0) {
    throw 'The Linux CI release inventory is invalid.'
}

$json = gh api --paginate --slurp "repos/$env:GITHUB_REPOSITORY/actions/runs/$($run.id)/attempts/$($run.run_attempt)/jobs?per_page=100"
if ($LASTEXITCODE -ne 0) { throw 'Could not read the jobs for the latest main CI attempt.' }
$jobPages = ($json -join "`n") | ConvertFrom-Json
$jobs = @($jobPages | ForEach-Object { $_.jobs })
$created = [DateTimeOffset] $run.created_at
$lastCompletion = $created
foreach ($name in $inventory.requiredJobs) {
    $required = @($jobs | Where-Object { $_.name -ceq $name })
    if ($required.Count -ne 1) { throw "Required main CI job '$name' must appear once in attempt $($run.run_attempt)." }
    $job = $required[0]
    if ($job.status -cne 'completed' -or $job.conclusion -cne 'success' -or !$job.completed_at) {
        throw "Required main CI job '$name' must complete successfully."
    }
    if (!($job.labels | Where-Object { $_ -cin $inventory.allowedRunnerLabels })) {
        throw "Required main CI job '$name' must run on an allowed Ubuntu runner."
    }
    $completed = [DateTimeOffset] $job.completed_at
    if ($completed -lt $created) { throw "Required main CI job '$name' completed before the run was created." }
    if ($completed -gt $lastCompletion) { $lastCompletion = $completed }
}
$elapsedSeconds = ($lastCompletion - $created).TotalSeconds
if ($elapsedSeconds -gt $inventory.maxSeconds) {
    throw "Required main CI jobs took $elapsedSeconds seconds. The limit is $($inventory.maxSeconds) seconds."
}
Write-Output "Verified main $head and normal CI run $($run.id), attempt $($run.run_attempt). Required Linux jobs completed in $elapsedSeconds seconds."
