<#
.SYNOPSIS
    Runs the app against an engine that uses YoutubeDownloadHelper.FakeYtDlp, for UI work (no network, no YouTube).

.DESCRIPTION
    Builds the engine, FakeYtDlp and the app, starts the engine on a data folder of its own with every tool pointed
    at FakeYtDlp, sets its download folder inside that data folder, and starts the app on the same data folder. The app
    restarts the engine the same way if it stops. Queue https://fake.test/<scenario> URLs (see the FakeYtDlp README).
    The real data folder (%LOCALAPPDATA%\YoutubeDownloadHelperData) is never touched.

.EXAMPLE
    ./scripts/Start-DevApp.ps1
    ./scripts/Start-DevApp.ps1 -Configuration Release -NoBuild
#>
param(
    [string] $DataRoot = (Join-Path ([IO.Path]::GetTempPath()) 'YoutubeDownloadHelper.Dev'),
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Debug',
    [switch] $NoBuild
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent

if (-not $NoBuild) {
    foreach ($project in 'src/YoutubeDownloadHelper.Engine', 'tools/YoutubeDownloadHelper.FakeYtDlp', 'src/YoutubeDownloadHelper.App') {
        dotnet build (Join-Path $repo $project) -c $Configuration --nologo -v quiet
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }
}

$engine = Join-Path $repo "src/YoutubeDownloadHelper.Engine/bin/$Configuration/net10.0-windows/YoutubeDownloadHelper.Engine.exe"
$fake = Join-Path $repo "tools/YoutubeDownloadHelper.FakeYtDlp/bin/$Configuration/net10.0/YoutubeDownloadHelper.FakeYtDlp.exe"
$app = Join-Path $repo "src/YoutubeDownloadHelper.App/bin/$Configuration/net10.0-windows10.0.19041.0/YoutubeDownloadHelper.exe"
foreach ($file in $engine, $fake, $app) {
    if (-not (Test-Path $file)) { throw "$file is missing; build first (or drop -NoBuild)." }
}

New-Item -ItemType Directory -Force $DataRoot | Out-Null
$discovery = Join-Path $DataRoot 'engine.json'

# Start the engine first, so its download folder can be set before anything is queued. A second engine on the same
# data folder exits at once (exit code 3), so this is safe when one already runs.
$engineArgs = @("--Engine:DataRoot=$DataRoot") + ('YtDlp', 'Ffmpeg', 'Deno' | ForEach-Object { "--Engine:Tools:$_=$fake" })
Start-Process -FilePath $engine -ArgumentList ($engineArgs | ForEach-Object { "`"$_`"" }) -WindowStyle Hidden | Out-Null

$deadline = (Get-Date).AddSeconds(15)
while (-not (Test-Path $discovery)) {
    if ((Get-Date) -gt $deadline) { throw "The engine did not start; see $DataRoot\logs." }
    Start-Sleep -Milliseconds 200
}

$info = Get-Content $discovery -Raw | ConvertFrom-Json
$body = @{ downloadFolder = (Join-Path $DataRoot 'downloads') } | ConvertTo-Json
Invoke-RestMethod -Method Patch -Uri "$($info.baseUrl)/api/v1/settings" -Headers @{ Authorization = "Bearer $($info.token)" } `
    -ContentType 'application/json' -Body $body | Out-Null

Write-Host "Engine $($info.pid) at $($info.baseUrl), data folder $DataRoot"
& $app --data-root $DataRoot --engine $engine --fake-tools $fake
