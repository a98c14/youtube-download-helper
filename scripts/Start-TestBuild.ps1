<#
.SYNOPSIS
    Builds the current checkout into artifacts/test-build and runs it against real YouTube, on a test data folder.

.DESCRIPTION
    The development test build: real yt-dlp, ffmpeg and deno, real login, real downloads, without touching the installed
    app. Every run publishes to the same place, so this one script is how a development build is tried by hand:

    - Build:       artifacts/test-build/bin/app (YoutubeDownloadHelper.exe) and artifacts/test-build/bin/engine
                   (YoutubeDownloadHelper.Engine.exe), Release, framework-dependent. The app is started with --engine
                   pointing at the engine, because a development build does not have the two side by side.
    - Shortcut:    artifacts/test-build/Youtube İndirgeç (test).lnk opens the build again with the same arguments.
                   Never start bin\app\YoutubeDownloadHelper.exe directly: it would look for the engine next to itself
                   and use the installed app's data folder.
    - Data folder: %LOCALAPPDATA%\YoutubeDownloadHelperTestData (tools, login, settings, queue, logs). Not the
                   installed app's YoutubeDownloadHelperData: a branch's migrations may still change before they are
                   merged, and an installed app can't open a database a newer build migrated. The mutexes are per data
                   folder, so the installed app can keep running.
    - Schema:      new migrations are applied by the engine. When a migration this test state.db already has was
                   edited or removed since, the state.db (queue, history, settings) is moved to
                   <data folder>\schema-reset\<time> and recreated. Login, tools and app.json are kept.

    Before building, a test build that is still running (anything started from artifacts/test-build) is stopped.

    The first run installs the tools into the test data folder (the setup wizard shows it) and needs a login of its
    own for members-only videos. Downloads go to the download folder set in that data folder (Settings → Downloads).

.EXAMPLE
    ./scripts/Start-TestBuild.ps1            # build and run
    ./scripts/Start-TestBuild.ps1 -NoBuild   # run the last build again
    ./scripts/Start-TestBuild.ps1 -Reset     # start from an empty test data folder (logs out, reinstalls tools)
#>
param(
    [switch] $NoBuild,
    [switch] $Reset,
    [string] $DataRoot = (Join-Path $env:LOCALAPPDATA 'YoutubeDownloadHelperTestData')
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$buildRoot = Join-Path $repo 'artifacts/test-build'
$appDir = Join-Path $buildRoot 'bin/app'
$engineDir = Join-Path $buildRoot 'bin/engine'
# "Youtube İndirgeç (test)", escaped so the file's encoding can't break it.
$shortcut = Join-Path $buildRoot "Youtube $([char]0x130)ndirge$([char]0xE7) (test).lnk"
$app = Join-Path $appDir 'YoutubeDownloadHelper.exe'
$engine = Join-Path $engineDir 'YoutubeDownloadHelper.Engine.exe'

if ([IO.Path]::GetFullPath($DataRoot).TrimEnd('\') -ieq (Join-Path $env:LOCALAPPDATA 'YoutubeDownloadHelperData')) {
    throw "That is the installed app's data folder; the test build uses a folder of its own."
}

# Stop a test build that still runs: its files are about to be replaced, and its engine holds state.db.
$prefix = [IO.Path]::GetFullPath($buildRoot).TrimEnd('\') + '\'
$running = Get-Process -Name 'YoutubeDownloadHelper', 'YoutubeDownloadHelper.Engine' -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and $_.Path.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) }
if ($running) {
    Write-Host "Stopping the running test build ($(@($running).Count) process(es))"
    $running | Stop-Process -Force
    $running | Wait-Process -Timeout 15 -ErrorAction SilentlyContinue
}

# A process that was just stopped can hold its files for a moment.
function Remove-Folder([string] $path) {
    for ($try = 1; Test-Path $path; $try++) {
        try { Remove-Item $path -Recurse -Force -ErrorAction Stop }
        catch { if ($try -ge 20) { throw } Start-Sleep -Milliseconds 500 }
    }
}

if (-not $NoBuild) {
    $projects = @{
        $appDir    = 'src/YoutubeDownloadHelper.App/YoutubeDownloadHelper.App.csproj'
        $engineDir = 'src/YoutubeDownloadHelper.Engine/YoutubeDownloadHelper.Engine.csproj'
    }
    # The earlier layout (app/ and engine/ at the top) had exes that started without --engine/--data-root.
    foreach ($old in 'app', 'engine') {
        Remove-Folder (Join-Path $buildRoot $old)
    }
    foreach ($out in $projects.Keys) {
        Remove-Folder $out
        dotnet publish (Join-Path $repo $projects[$out]) -c Release -o $out --nologo -v quiet
        if ($LASTEXITCODE -ne 0) { throw "Publishing $($projects[$out]) failed (exit code $LASTEXITCODE)." }
    }
}
foreach ($file in $app, $engine) {
    if (-not (Test-Path $file)) { throw "$file is missing; run without -NoBuild." }
}

if ($Reset -and (Test-Path $DataRoot)) {
    Write-Host "Deleting the test data folder $DataRoot"
    Remove-Item $DataRoot -Recurse -Force
}
New-Item -ItemType Directory -Force $DataRoot | Out-Null

# A new migration is applied by the engine as usual. But a migration this test database already has that was since
# edited or removed (a branch reworking its own new migration, or switching to a branch without it) leaves a state.db
# that looks migrated and isn't: start the database over then.
$migrations = Get-ChildItem (Join-Path $repo 'src/YoutubeDownloadHelper.Core/Persistence/Migrations') -Filter *.cs |
    Where-Object Name -NotLike '*ModelSnapshot.cs' | Sort-Object Name
$current = @{}
foreach ($file in $migrations) { $current[$file.Name] = (Get-FileHash $file.FullName -Algorithm SHA256).Hash }
$hashFile = Join-Path $DataRoot 'test-build-migrations.txt'
$stateDb = Join-Path $DataRoot 'state.db'
$known = if (Test-Path $hashFile) { @(Get-Content $hashFile | Where-Object { $_ }) } else { @() }
$changed = $known | Where-Object { $name, $hash = $_ -split ' ', 2; $current[$name] -ne $hash }
$unknownState = (Test-Path $stateDb) -and -not (Test-Path $hashFile)
if ((Test-Path $stateDb) -and ($changed -or $unknownState)) {
    $resetDir = Join-Path $DataRoot ("schema-reset\" + (Get-Date -Format 'yyyyMMdd-HHmmss'))
    New-Item -ItemType Directory -Force $resetDir | Out-Null
    Get-ChildItem $DataRoot -Filter 'state.db*' | Move-Item -Destination $resetDir
    Write-Host "An applied migration changed: the queue, history and settings start over (old state.db in $resetDir)" `
        -ForegroundColor Yellow
}
$current.Keys | Sort-Object | ForEach-Object { "$_ $($current[$_])" } | Set-Content $hashFile
Remove-Item (Join-Path $DataRoot 'test-build-schema.txt') -ErrorAction SilentlyContinue

# The exes alone would start on the installed app's data folder and look for the engine next to the app. The shortcut
# carries both arguments, so the test build can be opened again (or pinned) without this script.
$appArgs = "--data-root `"$DataRoot`" --engine `"$engine`""
# WScript.Shell saves through the ANSI code page (İ would become I), so save under an ASCII name and rename.
Get-ChildItem $buildRoot -Filter '*.lnk' | Remove-Item -Force
$asciiShortcut = Join-Path $buildRoot 'test-build.lnk'
$link = (New-Object -ComObject WScript.Shell).CreateShortcut($asciiShortcut)
$link.TargetPath = $app
$link.Arguments = $appArgs
$link.WorkingDirectory = $appDir
$link.IconLocation = "$app,0"
$link.Description = 'Development test build (test data folder)'
$link.Save()
Move-Item $asciiShortcut $shortcut -Force

$commit = git -C $repo rev-parse --short HEAD
$branch = git -C $repo rev-parse --abbrev-ref HEAD
$dirty = if (git -C $repo status --porcelain) { ' + uncommitted changes' } else { '' }
Write-Host "Test build of $branch @ $commit$dirty"
Write-Host "  open again: $shortcut (not the exe in bin\)"
Write-Host "  data:       $DataRoot (logs in $DataRoot\logs)"

Start-Process -FilePath $app -ArgumentList $appArgs -WorkingDirectory $appDir
