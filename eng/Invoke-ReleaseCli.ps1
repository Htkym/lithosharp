function Invoke-LithoSharpReleaseCli {
    [CmdletBinding()]
    param(
        [string] $ToolPath,
        [Parameter(Mandatory)][string[]] $Arguments,
        [string] $Evidence,
        [int] $ExpectedExit = 0,
        [int] $TimeoutSeconds = 120
    )

    if (!$ToolPath) { $ToolPath = Join-Path $PSScriptRoot '../src/LithoSharp.Tool/bin/Release/net11.0/LithoSharp.Tool.dll' }
    $tool = (Resolve-Path -LiteralPath $ToolPath -ErrorAction Stop).ProviderPath
    $managed = [IO.Path]::GetExtension($tool) -eq '.dll'
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = if ($managed) { 'dotnet' } else { $tool }
    if ($managed) { $start.ArgumentList.Add($tool) }
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = $start.StandardErrorEncoding = [Text.Encoding]::UTF8
    foreach ($argument in $Arguments) { $start.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($start)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (!$process.WaitForExit(1000 * $TimeoutSeconds)) {
            if (!$process.HasExited) { $process.Kill($true) }
            $process.WaitForExit()
            throw "Timed out running $($Arguments[0])."
        }
        $text = $stdout.GetAwaiter().GetResult()
        $errorText = $stderr.GetAwaiter().GetResult()
        if ($Evidence) {
            [IO.File]::WriteAllText("$Evidence.stdout.json", $text)
            [IO.File]::WriteAllText("$Evidence.stderr.txt", $errorText)
        }
        if ($process.ExitCode -ne $ExpectedExit) {
            throw "Expected exit $ExpectedExit from $($Arguments[0]), got $($process.ExitCode). $errorText $text"
        }
        if ([string]::IsNullOrWhiteSpace($text)) { throw "No machine output from $($Arguments[0]). $errorText" }
        return $text | ConvertFrom-Json -Depth 100
    }
    finally { $process.Dispose() }
}
