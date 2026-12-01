<#
.SYNOPSIS
    Builds the Velopack release: Setup.exe, the full package and the release feed files (PLAN.md §9).

.DESCRIPTION
    Publishes YoutubeDownloadHelper.exe and YoutubeDownloadHelper.Engine.exe self-contained for win-x64, merges them
    into one folder (see the merge rules below for files both publish), and runs `vpk pack` into the output folder. The
    release workflow (.github/workflows/release.yml) runs this script and then `vpk upload github`; locally it is
    the way to try an install. vpk is the local tool pinned in .config/dotnet-tools.json, at the same version as the
    Velopack package.

    Delta packages are off (--delta none): vpk 1.2.161 cannot build them with the non-ASCII pack title
    (velopack#1105, docs/spikes/velopack.md). Drop the flag once a stable vpk includes velopack#1113.

.EXAMPLE
    ./scripts/Build-Release.ps1 -Version 0.1.0
    # Installs per user, no admin: artifacts/release/YoutubeDownloadHelper-win-Setup.exe
#>
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$')]
    [string] $Version,
    [string] $OutputDir
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
if (-not $OutputDir) { $OutputDir = Join-Path $repo 'artifacts/release' }
$publishRoot = Join-Path $repo "artifacts/publish/$Version"
$packDir = Join-Path $publishRoot 'package'

function Invoke-Checked([string] $what, [scriptblock] $command) {
    & $command
    if ($LASTEXITCODE -ne 0) { throw "$what failed (exit code $LASTEXITCODE)." }
}

# Names come from AppIdentity (src/YoutubeDownloadHelper.Contracts/AppIdentity.cs); the title is the only non-ASCII one.
$packId = 'YoutubeDownloadHelper'
$packTitle = "Youtube $([char]0x130)ndirge$([char]0xE7)" # Youtube I-dot ndirge c-cedilla; escaped so the file's encoding can't break it
$mainExe = 'YoutubeDownloadHelper.exe'

if (Test-Path $publishRoot) { Remove-Item $publishRoot -Recurse -Force }
New-Item -ItemType Directory -Force $packDir, $OutputDir | Out-Null

Invoke-Checked 'dotnet tool restore' { dotnet tool restore }

$projects = @{
    app    = 'src/YoutubeDownloadHelper.App/YoutubeDownloadHelper.App.csproj'
    engine = 'src/YoutubeDownloadHelper.Engine/YoutubeDownloadHelper.Engine.csproj'
}
foreach ($name in $projects.Keys) {
    $out = Join-Path $publishRoot $name
    Invoke-Checked "Publishing $name" {
        dotnet publish (Join-Path $repo $projects[$name]) -c Release -r win-x64 --self-contained -o $out `
            -p:Version=$Version
    }
}

# Merge. The runtime and the shared assemblies appear in both publishes, and some differ:
# - The same assembly from a NuGet package (app) and from the ASP.NET shared framework (engine): same assembly
#   version, different build. The higher file version wins, so neither exe gets an older build than it was built with.
# - WindowsBase, System.Drawing, ...: the Windows Desktop runtime (app) has the real assembly, the base runtime
#   (engine) a facade with the same version. The app's wins: it is a superset, and WPF/WinForms need it.
# Anything else that differs (no file version on both sides) fails the build.
function Get-FileVersion([string] $path) {
    $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($path)
    if ($info.FileMajorPart -eq 0 -and $info.FileMinorPart -eq 0 -and $info.FileBuildPart -eq 0) { return $null }
    [version]::new($info.FileMajorPart, $info.FileMinorPart, $info.FileBuildPart, $info.FilePrivatePart)
}
foreach ($name in 'app', 'engine') {
    $source = Join-Path $publishRoot $name
    foreach ($file in Get-ChildItem $source -Recurse -File) {
        $relative = [IO.Path]::GetRelativePath($source, $file.FullName)
        $target = Join-Path $packDir $relative
        if (Test-Path $target) {
            if ((Get-FileHash $target).Hash -ne (Get-FileHash $file.FullName).Hash) {
                $kept = Get-FileVersion $target
                $other = Get-FileVersion $file.FullName
                if ($null -eq $kept -or $null -eq $other) {
                    throw "The app and the engine publish different files at '$relative'."
                }
                if ($other -gt $kept) {
                    Copy-Item $file.FullName $target -Force
                    Write-Host "Shared file ${relative}: $name's $other replaces $kept"
                } else {
                    Write-Host "Shared file ${relative}: keeping $kept over $name's $other"
                }
            }
            continue
        }
        New-Item -ItemType Directory -Force (Split-Path $target -Parent) | Out-Null
        Copy-Item $file.FullName $target
    }
}
foreach ($exe in $mainExe, 'YoutubeDownloadHelper.Engine.exe') {
    if (-not (Test-Path (Join-Path $packDir $exe))) { throw "$exe is missing from the package." }
}

Invoke-Checked 'vpk pack' {
    dotnet vpk pack --packId $packId --packTitle $packTitle --packAuthors a98c14 --packVersion $Version `
        --packDir $packDir --mainExe $mainExe --runtime win-x64 --delta none --outputDir $OutputDir `
        --icon (Join-Path $repo 'src/YoutubeDownloadHelper.App/Resources/AppIcon.ico')
}

Get-ChildItem $OutputDir -File | Format-Table Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } } -AutoSize
