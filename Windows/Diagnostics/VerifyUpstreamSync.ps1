#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $ResultsDirectory,
    [switch] $UseInstalledRuntime,
    [switch] $SkipBuild
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (-not [IO.Path]::IsPathFullyQualified($ResultsDirectory)) {
    throw 'ResultsDirectory must be an absolute path to a new or empty directory.'
}
$ResultsDirectory = [IO.Path]::GetFullPath($ResultsDirectory)
if ((Test-Path -LiteralPath $ResultsDirectory) -and @(Get-ChildItem -LiteralPath $ResultsDirectory -Force).Count -gt 0) {
    throw 'Existing results and profiles will not be overwritten.'
}
New-Item -ItemType Directory -Path $ResultsDirectory -Force | Out-Null
$repository = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$executable = Join-Path $repository 'Windows\bin\x64\Probe\net8.0-windows10.0.19041.0\win-x64\WinNewsWire.exe'
$ui = Join-Path $ResultsDirectory 'ui'

function Invoke-Probe([string] $Flag, [string] $ResultFile, [string[]] $Required) {
    $arguments = @(('"' + $ui + '"'), $Flag)
    if ($UseInstalledRuntime) { $arguments += '--installed-runtime' }
    $process = Start-Process -FilePath $executable -ArgumentList $arguments -PassThru
    try {
        $deadline = [DateTime]::UtcNow.AddSeconds(90)
        while (-not $process.HasExited -and $process.MainWindowHandle -eq 0 -and [DateTime]::UtcNow -lt $deadline) {
            Start-Sleep -Milliseconds 200
            $process.Refresh()
        }
        if (-not $process.HasExited) {
            Write-Host "WinUI probe PID $($process.Id), responding=$($process.Responding)"
        }
        if (-not $process.WaitForExit(600000)) { throw 'The upstream probe exceeded ten minutes.' }
        $results = @(Get-Content -LiteralPath (Join-Path $ui $ResultFile) -Raw | ConvertFrom-Json)
        $failed = @($results | Where-Object { -not $_.Passed })
        if ($process.ExitCode -ne 0 -or $failed.Count -gt 0) {
            $failed | Format-List Name, Error | Out-String | Write-Host
            throw "The upstream probe failed. See $ui"
        }
        foreach ($name in $Required + @('Window state capture before shutdown', 'Runtime shutdown drains account work')) {
            if (-not ($results | Where-Object { $_.Name -eq $name -and $_.Passed })) {
                throw "The required native check did not pass: $name"
            }
        }
        return $results
    }
    finally {
        if (-not $process.HasExited) { Stop-Process -Id $process.Id -Force }
    }
}

Push-Location $repository
try {
    if (-not $SkipBuild) {
        $build = @('build', 'Windows\WinNewsWire.csproj', '--no-restore', '--nologo', '--verbosity', 'quiet',
            '-c', 'Probe', '-p:ParityProbe=true', '-p:Platform=x64', '-p:RuntimeIdentifier=win-x64', '-p:PublishReadyToRun=false')
        if ($UseInstalledRuntime) { $build += '-p:WindowsAppSDKSelfContained=false' }
        & dotnet @build
        if ($LASTEXITCODE -ne 0) { throw 'The upstream diagnostic app did not build.' }
    }
    $first = @(Invoke-Probe '--upstream-sync' 'results.json' @(
        'Native Miniflux setup, sync, subscription mutations and authentication changes',
        'Upstream reader media and Tiqoe typography in WebView2',
        'Reader cleanup waits for linked theme stylesheets',
        'Theme navigation and inactive-window double-click commands'
    ))
    $restart = @(Invoke-Probe '--upstream-sync-restart' 'restart-results.json' @(
        'Miniflux account, credentials, subscriptions and statuses survive app restart'
    ))
    [pscustomobject]@{ NativeChecks = $first.Count + $restart.Count; ResultsDirectory = $ResultsDirectory }
}
finally { Pop-Location }
