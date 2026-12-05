#Requires -Version 7
<#
.SYNOPSIS
    Starts the app on FakeYtDlp (via Start-DevApp.ps1), queues sample downloads and saves PNGs of its windows.

.DESCRIPTION
    Uses a fresh data folder of its own (first run marked as done), so every run starts from the same state. It runs
    scripts/Start-DevApp.ps1 in a hidden PowerShell, queues https://fake.test/... URLs so the queue shows completed,
    failed, waiting, paused, downloading and queued items (unless -NoSampleItems), then captures each requested window
    with PrintWindow into <OutputDir>/<Prefix><name>.png (the name in kebab case: settings-general.png). Dialogs are opened through UI Automation (their toolbar
    button) and closed again. The app and the engine it started are stopped at the end, and the data folder is deleted.

    Window names: Main, Settings, Watchers, Add, AddResults, Picker, PickerTabs, SettingsGeneral, SettingsDownloads,
    SettingsAccount, SettingsUpdates, SettingsAdvanced, WatcherEditor. Main and Settings are the ones the redesign issues
    compare. AddResults submits a valid, an already queued and an invalid line in the Add dialog and captures its
    results; Picker opens a 30-video playlist (one entry already queued, so it shows the marker) and PickerTabs a channel
    URL without a tab, both through the Add dialog. Settings<Page> selects that page of the Settings window. Watchers
    and WatcherEditor first create three sample watchers; WatcherEditor presses Add in the Watchers window and looks up
    a channel URL. RowMenu right-clicks the selected row (-SelectTitle, else the first row) and captures the main window
    with its row menu open (from the screen, as the menu is a popup of its own). Wizard starts without the first run marked as done and captures every page of the first-run wizard
    (wizard-1-language.png … wizard-7-done.png; Next on each page, Skip on "start with Windows" so nothing is
    registered), then finishes it. Login opens the login window from Settings → Account (WebView2 loads Google's
    sign-in page, so it needs the network).

.EXAMPLE
    ./scripts/Capture-Screenshots.ps1 -OutputDir docs/screenshots/102 -Prefix before-
    ./scripts/Capture-Screenshots.ps1 -OutputDir out -Windows Main, Settings, Watchers, Add -Language en -NoBuild
    ./scripts/Capture-Screenshots.ps1 -OutputDir out -Windows AddResults, Picker, PickerTabs -NoSampleItems
    ./scripts/Capture-Screenshots.ps1 -OutputDir docs/screenshots/105 -Windows Wizard, Login -Language tr -NoSampleItems
    ./scripts/Capture-Screenshots.ps1 -OutputDir out -Windows Main, RowMenu -Transcripts -NoSampleItems -SelectTitle 'City walk with captions'
#>
param(
    [string] $OutputDir = 'screenshots',
    [string] $Prefix = '',
    [ValidateSet('Main', 'Settings', 'Watchers', 'Add', 'AddResults', 'Picker', 'PickerTabs', 'SettingsGeneral', 'SettingsDownloads',
        'SettingsAccount', 'SettingsUpdates', 'SettingsAdvanced', 'WatcherEditor', 'Wizard', 'Login', 'RowMenu')]
    [string[]] $Windows = @('Main', 'Settings'),
    # The UI language (tr or en); the app's default when omitted.
    [string] $Language,
    # Main window size in device-independent pixels; left as the app opens it when omitted.
    [int] $Width,
    [int] $Height,
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Debug',
    [switch] $NoBuild,
    [switch] $NoSampleItems,
    # Extra paused items queued after the samples (e.g. 1000, to look at a long, scrolled table).
    [int] $BulkItems = 0,
    # Selects the row with this title before capturing, so the details pane shows it.
    [string] $SelectTitle,
    # Runs the app DPI-unaware (__COMPAT_LAYER=DPIUNAWARE) and captures without DPI scaling, which gives a 100%
    # (96 DPI) picture on a monitor scaled above 100%.
    [switch] $Unscaled,
    # Scrolls the queue table from top to bottom in 200 steps (UI Automation) and prints how long it took.
    [switch] $ScrollTest,
    # Transcripts (#114): turns the saveTranscript setting on, shows the Transcript column (after Status; Speed and ETA
    # hidden) and queues items whose transcripts end Ready (automatic and manual captions), Not available, Waiting
    # (caption 429, retried after 30 s, then 2 min), Failed (the .md path is taken by a folder), Queued (a paused
    # download) and none. Use with -NoSampleItems: the samples' stuck downloads would hold both slots.
    [switch] $Transcripts
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$OutputDir = [IO.Path]::GetFullPath($OutputDir, (Get-Location).Path)
New-Item -ItemType Directory -Force $OutputDir | Out-Null

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Windows.Forms
if (-not ('YdhCapture.Native' -as [type])) {
    Add-Type -ReferencedAssemblies System.Collections, System.Runtime.InteropServices -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace YdhCapture
{
    public static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        private delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr lParam);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
        [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT rect, int size);
        [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);

        public static void RightClick(int x, int y)
        {
            SetCursorPos(x, y);
            mouse_event(0x0008 /* RIGHTDOWN */, 0, 0, 0, UIntPtr.Zero);
            mouse_event(0x0010 /* RIGHTUP */, 0, 0, 0, UIntPtr.Zero);
        }

        // The visible frame on the screen: left, top, width, height.
        public static int[] Frame(IntPtr hwnd)
        {
            RECT frame;
            if (DwmGetWindowAttribute(hwnd, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out frame, Marshal.SizeOf<RECT>()) != 0) GetWindowRect(hwnd, out frame);
            return new[] { frame.Left, frame.Top, frame.Right - frame.Left, frame.Bottom - frame.Top };
        }

        public static void UsePhysicalPixels() { SetProcessDpiAwarenessContext(new IntPtr(-4)); }

        public static IntPtr[] Windows(int processId)
        {
            var found = new List<IntPtr>();
            EnumWindows((hwnd, _) =>
            {
                uint pid;
                GetWindowThreadProcessId(hwnd, out pid);
                if (pid == processId && IsWindowVisible(hwnd) && Title(hwnd).Length > 0) found.Add(hwnd);
                return true;
            }, IntPtr.Zero);
            return found.ToArray();
        }

        public static string Title(IntPtr hwnd)
        {
            var text = new StringBuilder(512);
            GetWindowText(hwnd, text, text.Capacity);
            return text.ToString();
        }

        [DllImport("user32.dll")] private static extern uint GetDpiForSystem();

        // The monitor scale (1.5 at 150%), also for a DPI-unaware window that DWM stretches.
        public static double SystemScale() { return GetDpiForSystem() / 96.0; }

        public static void Resize(IntPtr hwnd, int width, int height, bool unaware)
        {
            var scale = unaware ? SystemScale() : GetDpiForWindow(hwnd) / 96.0;
            SetWindowPos(hwnd, IntPtr.Zero, 40, 40, (int)(width * scale), (int)(height * scale), 0x0004 /* NOZORDER */);
        }

        public static void Front(IntPtr hwnd) { SetForegroundWindow(hwnd); }

        // Off the window, so no hover state shows in the picture.
        public static void MouseAway() { SetCursorPos(0, 0); }

        public static void Close(IntPtr hwnd) { SendMessage(hwnd, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero); }

        // The window size, then the visible frame inside it (DWM bounds, without the invisible resize border).
        public static int[] Bounds(IntPtr hwnd)
        {
            RECT window, frame;
            GetWindowRect(hwnd, out window);
            if (DwmGetWindowAttribute(hwnd, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out frame, Marshal.SizeOf<RECT>()) != 0) frame = window;
            return new[] { window.Right - window.Left, window.Bottom - window.Top,
                frame.Left - window.Left, frame.Top - window.Top, frame.Right - frame.Left, frame.Bottom - frame.Top };
        }

        // PW_RENDERFULLCONTENT: WPF draws with DirectX.
        public static bool Print(IntPtr hwnd, IntPtr hdc) { return PrintWindow(hwnd, hdc, 2); }
    }
}
'@
}
[YdhCapture.Native]::UsePhysicalPixels()
if ($Unscaled) { $env:__COMPAT_LAYER = 'DPIUNAWARE' }

function Save-Window([IntPtr] $hwnd, [string] $path) {
    $b = [YdhCapture.Native]::Bounds($hwnd)
    $full = [System.Drawing.Bitmap]::new($b[0], $b[1], [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    try {
        $g = [System.Drawing.Graphics]::FromImage($full)
        $hdc = $g.GetHdc()
        try { [YdhCapture.Native]::Print($hwnd, $hdc) | Out-Null } finally { $g.ReleaseHdc($hdc); $g.Dispose() }
        # A DPI-unaware window prints its own 96 DPI picture, unstretched, in the top-left corner.
        $k = if ($Unscaled) { [YdhCapture.Native]::SystemScale() } else { 1 }
        $crop = [System.Drawing.Rectangle]::new([int]($b[2] / $k), [int]($b[3] / $k), [int]($b[4] / $k), [int]($b[5] / $k))
        $visible = $full.Clone($crop, $full.PixelFormat)
        try { $visible.Save($path, [System.Drawing.Imaging.ImageFormat]::Png) } finally { $visible.Dispose() }
    }
    finally { $full.Dispose() }
    Write-Host "Saved $path"
}

# From the screen rather than PrintWindow, so popups over the window (a context menu) are in the picture.
function Save-Screen([IntPtr] $hwnd, [string] $path) {
    $f = [YdhCapture.Native]::Frame($hwnd)
    $bitmap = [System.Drawing.Bitmap]::new($f[2], $f[3], [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    try {
        $g = [System.Drawing.Graphics]::FromImage($bitmap)
        try { $g.CopyFromScreen($f[0], $f[1], 0, 0, $bitmap.Size) } finally { $g.Dispose() }
        $bitmap.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    }
    finally { $bitmap.Dispose() }
    Write-Host "Saved $path"
}

function Get-Label([string] $key) {
    # The window titles and toolbar labels in both languages, straight from the .resx files.
    $labels = foreach ($file in 'Strings.resx', 'Strings.en.resx') {
        [xml] $resx = Get-Content (Join-Path $repo "src/YoutubeDownloadHelper.App/Resources/$file") -Raw
        ($resx.root.data | Where-Object name -EQ $key).value
    }
    $labels | Select-Object -Unique
}

function Wait-Until([scriptblock] $condition, [int] $seconds, [string] $what) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        $result = & $condition
        if ($result) { return $result }
        Start-Sleep -Milliseconds 250
    }
    throw "Timed out waiting for $what."
}

$dataRoot = Join-Path ([IO.Path]::GetTempPath()) "YoutubeDownloadHelper.Screenshots.$([Guid]::NewGuid().ToString('N').Substring(0, 8))"
New-Item -ItemType Directory -Force $dataRoot | Out-Null
$preferences = @{ firstRunCompleted = $true }
if ($Windows -contains 'Wizard') { $preferences.Remove('firstRunCompleted') }
# The engine's uiLanguage wins once the app connects (PLAN.md §7.5), so it is set there too, below.
$culture = switch ($Language) { 'en' { 'en-US' } 'tr' { 'tr-TR' } default { $Language } }
if ($Language) { $preferences.uiLanguage = $culture }
if ($Transcripts) {
    $columns = @(
        @('Position', 48, $true), @('Title', 1, $true), @('Channel', 120, $true), @('Status', 130, $true), @('Transcript', 90, $true),
        @('Progress', 130, $true), @('Size', 75, $true), @('Speed', 85, $false), @('Eta', 75, $false), @('Preset', 95, $true), @('Added', 135, $true))
    $preferences.queueColumns = @(for ($n = 0; $n -lt $columns.Count; $n++) {
        @{ key = $columns[$n][0]; width = $columns[$n][1]; visible = $columns[$n][2]; displayIndex = $n; star = $columns[$n][0] -eq 'Title' }
    })
}
$preferences | ConvertTo-Json | Set-Content (Join-Path $dataRoot 'app.json') -Encoding utf8NoBOM

$devArgs = @('-NoProfile', '-File', (Join-Path $PSScriptRoot 'Start-DevApp.ps1'), '-DataRoot', $dataRoot, '-Configuration', $Configuration)
if ($NoBuild) { $devArgs += '-NoBuild' }
$pwsh = (Get-Process -Id $PID).Path
$dev = Start-Process -FilePath $pwsh -ArgumentList ($devArgs | ForEach-Object { "`"$_`"" }) -WindowStyle Hidden -PassThru
if ($Unscaled) { Remove-Item Env:__COMPAT_LAYER }

$app = $null
$info = $null
try {
    $discovery = Join-Path $dataRoot 'engine.json'
    Wait-Until { (Test-Path $discovery) -or $dev.HasExited } 300 'the engine (Start-DevApp.ps1 builds first)' | Out-Null
    if (-not (Test-Path $discovery)) { throw "Start-DevApp.ps1 exited with code $($dev.ExitCode)." }
    $info = Get-Content $discovery -Raw | ConvertFrom-Json
    $headers = @{ Authorization = "Bearer $($info.token)" }
    $api = "$($info.baseUrl)/api/v1"
    if ($Language) {
        Invoke-RestMethod -Method Patch -Uri "$api/settings" -Headers $headers -ContentType 'application/json' -Body (@{ uiLanguage = $culture } | ConvertTo-Json) | Out-Null
    }
    if ($Transcripts) {
        Invoke-RestMethod -Method Patch -Uri "$api/settings" -Headers $headers -ContentType 'application/json' -Body (@{ saveTranscript = $true } | ConvertTo-Json) | Out-Null
    }

    $app = Wait-Until {
        Get-CimInstance Win32_Process -Filter "Name = 'YoutubeDownloadHelper.exe'" |
            Where-Object { $_.CommandLine -and $_.CommandLine.Contains($dataRoot, [StringComparison]::OrdinalIgnoreCase) } |
            Select-Object -First 1
    } 120 'the app process'
    $appId = [int] $app.ProcessId

    function Find-ById([IntPtr] $hwnd, [string] $id) {
        $root = [System.Windows.Automation.AutomationElement]::FromHandle($hwnd)
        Wait-Until {
            $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
                [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id))
        } 10 "the element '$id'"
    }

    $wizardWindow = [IntPtr]::Zero
    if ($Windows -contains 'Wizard') {
        # Without firstRunCompleted the wizard is shown instead of the main window (PLAN.md §7.2).
        $wizardTitles = Get-Label 'FirstRun_Title'
        $wizardWindow = Wait-Until {
            [YdhCapture.Native]::Windows($appId) | Where-Object { $wizardTitles -contains [YdhCapture.Native]::Title($_) } | Select-Object -First 1
        } 60 'the first-run wizard'
        [YdhCapture.Native]::Front($wizardWindow)
        [YdhCapture.Native]::MouseAway()
        $pages = 'language', 'welcome', 'folder', 'tools', 'login', 'autostart', 'done'
        for ($n = 0; $n -lt $pages.Count; $n++) {
            Start-Sleep -Milliseconds 1500
            Save-Window $wizardWindow (Join-Path $OutputDir "$($Prefix)wizard-$($n + 1)-$($pages[$n]).png")
            # Skip on "start with Windows": Next would register the dev build to start with Windows.
            $button = switch ($pages[$n]) { 'autostart' { 'SkipButton' } 'done' { 'FinishButton' } default { 'NextButton' } }
            (Find-ById $wizardWindow $button).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        }
        Wait-Until { -not ([YdhCapture.Native]::Windows($appId) -contains $wizardWindow) } 10 'the wizard to close' | Out-Null
        $Windows = @($Windows | Where-Object { $_ -ne 'Wizard' })
    }

    $main = Wait-Until { [YdhCapture.Native]::Windows($appId) | Where-Object { $_ -ne $wizardWindow } | Select-Object -First 1 } 60 'the main window'

    if (-not $NoSampleItems) {
        function Add-Sample([string] $url, [switch] $Paused) {
            $body = @{ urls = @($url); paused = [bool] $Paused } | ConvertTo-Json
            $response = Invoke-RestMethod -Method Post -Uri "$api/items" -Headers $headers -ContentType 'application/json' -Body $body
            $response.results[0].itemId
        }
        function Wait-State([long] $id, [string[]] $states, [int] $seconds = 60) {
            Wait-Until {
                $state = (Invoke-RestMethod -Uri "$api/items/$id" -Headers $headers).item.state
                if ($states -contains $state) { $state }
            } $seconds "item $id to reach $($states -join '/')"
        }

        # Two run at once, in queue order: finish the short ones first, then fill both slots with downloads that hang.
        $done = @(
            Add-Sample 'https://fake.test/success?id=fkdone00001&title=Morning%20walk%20in%20the%20old%20town&channel=City%20Walks&size=180M'
            Add-Sample 'https://fake.test/success?id=fkdone00002&title=Building%20a%20bookshelf%20from%20scratch&channel=Workshop%20Notes&size=420M'
            Add-Sample 'https://fake.test/removed?id=fkfail00001&title=Removed%20video'
            Add-Sample 'https://fake.test/http-429?id=fkwait00001&title=Late%20night%20jazz%20session&channel=Jazz%20Club'
        )
        foreach ($id in $done) { Wait-State $id 'completed', 'failed', 'waitingRetry', 'waitingAuth', 'waitingToolFix' | Out-Null }

        $paused = Add-Sample 'https://fake.test/hang?id=fkpause0001&title=Mountain%20lake%20timelapse%204K&channel=Slow%20TV&size=1600M&stop=0.37&speed=64M'
        Wait-State $paused 'downloading' | Out-Null
        Start-Sleep -Seconds 2
        Invoke-RestMethod -Method Post -Uri "$api/items/$paused/pause" -Headers $headers | Out-Null

        Add-Sample 'https://fake.test/hang?id=fkdown00001&title=Learning%20WPF%20layout%20in%20one%20hour&channel=Desktop%20Dev&size=900M&stop=0.64&speed=32M' | Out-Null
        Add-Sample 'https://fake.test/hang?id=fkdown00002&title=Live%20concert%20recording&channel=Stage%20Sessions&size=2G&stop=0.18&speed=48M' | Out-Null
        Add-Sample 'https://fake.test/success?id=fkqueue0001&title=Weekly%20news%20roundup&channel=News%20Desk' | Out-Null
        Add-Sample 'https://fake.test/success?id=fkqueue0002&title=Cooking%20pasta%20three%20ways&channel=Home%20Kitchen' | Out-Null
        Start-Sleep -Seconds 4
    }

    if ($Transcripts) {
        function Add-Transcript([string] $url, [bool] $transcript = $true, [switch] $Paused) {
            $body = @{ urls = @($url); transcript = $transcript; paused = [bool] $Paused } | ConvertTo-Json
            (Invoke-RestMethod -Method Post -Uri "$api/items" -Headers $headers -ContentType 'application/json' -Body $body).results[0].itemId
        }
        function Read-Item([long] $id) { (Invoke-RestMethod -Uri "$api/items/$id" -Headers $headers).item }
        function Wait-Transcript([long] $id, [string[]] $states) {
            Wait-Until { $item = Read-Item $id; if ($states -contains $item.transcriptState) { $item } } 90 "the transcript of item $id to reach $($states -join '/')"
        }

        $base = 'https://fake.test/success?size=240M'
        $ready = Add-Transcript "$base&id=fktrans0001&title=City%20walk%20with%20captions&channel=City%20Walks&captions=auto"
        $manual = Add-Transcript "$base&id=fktrans0002&title=Interview%20with%20a%20luthier&channel=Workshop%20Notes&captions=manual"
        $none = Add-Transcript "$base&id=fktrans0003&title=Rain%20sounds%20for%20sleep&channel=Slow%20TV&captions=none"
        Add-Transcript "$base&id=fktrans0004&title=Weekly%20news%20roundup&channel=News%20Desk" $false | Out-Null
        $failed = Add-Transcript "$base&id=fktrans0005&title=Building%20a%20bookshelf&channel=Workshop%20Notes&captions=auto" $false
        foreach ($id in $ready, $manual, $none) { Wait-Transcript $id 'ready', 'notAvailable' | Out-Null }

        # A folder where the .md goes: writing it fails (transcript.writeFailed, not retried).
        $video = (Wait-Until { $item = Read-Item $failed; if ($item.state -eq 'completed') { $item } } 60 "item $failed to complete").filePath
        New-Item -ItemType Directory -Force (Join-Path (Split-Path $video) ([IO.Path]::GetFileNameWithoutExtension($video) + '.transcript.md')) | Out-Null
        Invoke-RestMethod -Method Post -Uri "$api/items/$failed/transcript" -Headers $headers | Out-Null
        Wait-Transcript $failed 'failed' | Out-Null

        $waiting = Add-Transcript "$base&id=fktrans0006&title=Late%20night%20jazz%20session&channel=Jazz%20Club&captions=429"
        Wait-Until { $item = Read-Item $waiting; $item.transcriptState -eq 'queued' -and $item.transcriptError } 90 "item $waiting to wait for a retry" | Out-Null
        Add-Transcript 'https://fake.test/success?id=fktrans0007&title=Cooking%20pasta%20three%20ways&channel=Home%20Kitchen&captions=auto' -Paused | Out-Null
        Start-Sleep -Seconds 2
    }

    for ($i = 0; $i -lt $BulkItems; $i += 100) {
        $urls = foreach ($n in $i..([Math]::Min($i + 100, $BulkItems) - 1)) {
            $id = 'fkb' + $n.ToString('00000000', [Globalization.CultureInfo]::InvariantCulture)
            "https://fake.test/success?id=$id&title=Bulk%20item%20$n&channel=Bulk%20Channel"
        }
        $body = @{ urls = @($urls); paused = $true } | ConvertTo-Json
        Invoke-RestMethod -Method Post -Uri "$api/items" -Headers $headers -ContentType 'application/json' -Body $body | Out-Null
    }
    if ($BulkItems -gt 0) { Start-Sleep -Seconds 3 }

    if ($Width -gt 0 -and $Height -gt 0) { [YdhCapture.Native]::Resize($main, $Width, $Height, [bool] $Unscaled) }
    [YdhCapture.Native]::Front($main)
    [YdhCapture.Native]::MouseAway()
    Start-Sleep -Seconds 1

    $mainElement = [System.Windows.Automation.AutomationElement]::FromHandle($main)
    if ($SelectTitle) {
        # The cell text's DataItem ancestor is the row.
        $cell = Wait-Until {
            $mainElement.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
                [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty, $SelectTitle))
        } 15 "the row '$SelectTitle'"
        $row = $cell
        while ($row -and $row.Current.ControlType -ne [System.Windows.Automation.ControlType]::DataItem) {
            $row = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($row)
        }
        if ($row) {
            $row.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
            Start-Sleep -Milliseconds 800
        }
        else { Write-Warning "No row for '$SelectTitle'." }
    }

    if ($ScrollTest) {
        $grid = $mainElement.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
            [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'QueueGrid'))
        $scroll = $grid.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
        $watch = [Diagnostics.Stopwatch]::StartNew()
        foreach ($step in 0..200) { $scroll.SetScrollPercent(-1, $step / 2.0) }
        $down = $watch.ElapsedMilliseconds
        $watch.Restart()
        foreach ($step in 0..200) { $scroll.SetScrollPercent(-1, 100 - $step / 2.0) }
        Write-Host "Scroll test: rows $($grid.GetCurrentPattern([System.Windows.Automation.GridPattern]::Pattern).Current.RowCount), 201 steps down $down ms, up $($watch.ElapsedMilliseconds) ms"
    }
    $toolbarKey = @{ Settings = 'Toolbar_Settings'; Watchers = 'Toolbar_Watchers'; Add = 'Toolbar_Add' }
    $titleKey = @{ Settings = 'Settings_Title'; Watchers = 'Watchers_Title'; Add = 'Add_Title'; Picker = 'Picker_Title'; WatcherEditor = 'WatcherEditor_AddTitle' }
    $settingsPages = @('SettingsGeneral', 'SettingsDownloads', 'SettingsAccount', 'SettingsUpdates', 'SettingsAdvanced')

    if ($Windows | Where-Object { $_ -in 'Watchers', 'WatcherEditor' }) {
        # Sample watchers: a channel (videos and shorts), a playlist and a disabled playlist with a custom folder (FakeYtDlp
        # has a single channel).
        $samples = @(
            @{ url = 'https://fake.test/channel/videos?title=City%20Walks&channel=City%20Walks'; include = @{ videos = $true; shorts = $true } }
            @{ url = 'https://fake.test/playlist?id=PLjazzfavourites&count=5&title=Jazz%20favourites&channel=Jazz%20Club' }
            @{ url = 'https://fake.test/playlist?id=PLworkshopnotes&count=3&title=Workshop%20Notes&channel=Workshop%20Notes'; enabled = $false; folderOverride = 'D:\Videos\Workshop' }
        )
        foreach ($sample in $samples) {
            Invoke-RestMethod -Method Post -Uri "$api/watchers" -Headers $headers -ContentType 'application/json' -Body ($sample | ConvertTo-Json) | Out-Null
        }
        Start-Sleep -Seconds 3
    }

    function Find-Dialog([string] $titleKeyName, [IntPtr[]] $except) {
        $titles = Get-Label $titleKeyName
        Wait-Until {
            [YdhCapture.Native]::Windows($appId) | Where-Object { $except -notcontains $_ -and $titles -contains [YdhCapture.Native]::Title($_) } |
                Select-Object -First 1
        } 20 "the $titleKeyName window"
    }

    function Close-Dialog([IntPtr] $hwnd) {
        [YdhCapture.Native]::Close($hwnd)
        Wait-Until { -not ([YdhCapture.Native]::Windows($appId) -contains $hwnd) } 10 'a dialog to close' | Out-Null
    }

    # Opens a dialog through its toolbar button (the parent of the text element showing its label).
    function Open-Dialog([string] $name) {
        $labels = Get-Label $toolbarKey[$name]
        $text = $mainElement.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition) |
            Where-Object { $_.Current.ControlType -eq [System.Windows.Automation.ControlType]::Text -and $labels -contains $_.Current.Name } |
            Select-Object -First 1
        if (-not $text) { return $null }
        $button = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($text)
        while ($button -and $button.Current.ControlType -ne [System.Windows.Automation.ControlType]::Button) {
            $button = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($button)
        }
        $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Find-Dialog $titleKey[$name] @($main)
    }

    # Types the URL lines into the Add dialog and presses Add (UI Automation invokes asynchronously, so a picker it
    # opens doesn't block).
    function Submit-Add([IntPtr] $add, [string[]] $lines) {
        (Find-ById $add 'UrlBox').GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($lines -join "`r`n")
        (Find-ById $add 'AddButton').GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    }

    foreach ($name in $Windows) {
        $path = Join-Path $OutputDir "$Prefix$(($name -creplace '(?<=[a-z])([A-Z])', '-$1').ToLowerInvariant()).png"
        if ($name -eq 'Main') {
            Save-Window $main $path
            continue
        }

        if ($name -eq 'RowMenu') {
            $grid = Find-ById $main 'QueueGrid'
            $row = $grid.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection() | Select-Object -First 1
            if (-not $row) {
                $row = $grid.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
                    [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::DataItem))
            }
            $r = $row.Current.BoundingRectangle
            [YdhCapture.Native]::Front($main)
            [YdhCapture.Native]::RightClick([int]($r.Left + [Math]::Min(260, $r.Width / 3)), [int]($r.Top + $r.Height / 2))
            Start-Sleep -Milliseconds 1200
            Save-Screen $main $path
            [System.Windows.Forms.SendKeys]::SendWait('{ESC}')
            [YdhCapture.Native]::MouseAway()
            Start-Sleep -Milliseconds 500
            continue
        }

        $dialogName = if ($name -in 'AddResults', 'Picker', 'PickerTabs') { 'Add' }
                      elseif ($name -in $settingsPages -or $name -eq 'Login') { 'Settings' }
                      elseif ($name -eq 'WatcherEditor') { 'Watchers' }
                      else { $name }
        $dialog = Open-Dialog $dialogName
        if (-not $dialog) { Write-Warning "No toolbar button for $dialogName; skipped."; continue }

        switch ($name) {
            'AddResults' {
                # A new video, one already in the queue (the URL queued here first) and a line that is no URL.
                $queued = 'https://fake.test/success?id=fkaddqueued&title=Already%20queued%20video&channel=Fake%20Channel'
                $body = @{ urls = @($queued); paused = $true } | ConvertTo-Json
                Invoke-RestMethod -Method Post -Uri "$api/items" -Headers $headers -ContentType 'application/json' -Body $body | Out-Null
                Submit-Add $dialog @(
                    'https://fake.test/success?id=fkaddnew001&title=A%20new%20video%20to%20download&channel=Fake%20Channel',
                    $queued,
                    'hello world')
                $addRoot = [System.Windows.Automation.AutomationElement]::FromHandle($dialog)
                Wait-Until {
                    $results = $addRoot.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
                        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'ResultList'))
                    $results -and -not $results.Current.IsOffscreen
                } 30 'the Add results' | Out-Null
                Start-Sleep -Milliseconds 1500
                Save-Window $dialog $path
            }
            { $_ -in 'Picker', 'PickerTabs' } {
                $url = if ($name -eq 'Picker') { 'https://fake.test/playlist?count=30&title=Sample%20playlist&channel=Fake%20Channel' }
                       else { 'https://fake.test/channel/tabs?title=Sample%20channel&channel=Sample%20channel' }
                if ($name -eq 'Picker') {
                    # Queue the playlist's third entry first, so the picker marks it.
                    $resolved = Invoke-RestMethod -Method Post -Uri "$api/resolve" -Headers $headers -ContentType 'application/json' -Body (@{ url = $url } | ConvertTo-Json)
                    $body = @{ urls = @($resolved.entries[2].url); paused = $true } | ConvertTo-Json
                    Invoke-RestMethod -Method Post -Uri "$api/items" -Headers $headers -ContentType 'application/json' -Body $body | Out-Null
                }
                Submit-Add $dialog @($url)
                $picker = Find-Dialog $titleKey.Picker @($main, $dialog)
                Start-Sleep -Milliseconds 2000
                Save-Window $picker $path
                Close-Dialog $picker
                Start-Sleep -Milliseconds 500
            }
            { $_ -in $settingsPages } {
                # The page list's items are in the pages' order.
                $list = Find-ById $dialog 'PageList'
                $items = $list.FindAll([System.Windows.Automation.TreeScope]::Children,
                    [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem))
                $items[[array]::IndexOf($settingsPages, $name)].GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
                Start-Sleep -Milliseconds 1500
                Save-Window $dialog $path
            }
            'Login' {
                # Settings → Account → Log in opens the login window (no owner, so it outlives Settings).
                $list = Find-ById $dialog 'PageList'
                $items = $list.FindAll([System.Windows.Automation.TreeScope]::Children,
                    [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem))
                $items[[array]::IndexOf($settingsPages, 'SettingsAccount')].GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
                Start-Sleep -Milliseconds 800
                (Find-ById $dialog 'LogInButton').GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
                $login = Find-Dialog 'Login_Title' @($main, $dialog)
                [YdhCapture.Native]::Front($login)
                [YdhCapture.Native]::MouseAway()
                Start-Sleep -Seconds 8
                Save-Window $login $path
                Close-Dialog $login
            }
            'WatcherEditor' {
                (Find-ById $dialog 'AddWatcherButton').GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
                $editor = Find-Dialog $titleKey.WatcherEditor @($main, $dialog)
                (Find-ById $editor 'UrlBox').GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue(
                    'https://fake.test/channel/videos?title=Stage%20Sessions&channel=Stage%20Sessions')
                (Find-ById $editor 'LookUpButton').GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
                Start-Sleep -Milliseconds 2500
                Save-Window $editor $path
                Close-Dialog $editor
            }
            default {
                Start-Sleep -Milliseconds 1500
                Save-Window $dialog $path
            }
        }
        Close-Dialog $dialog
    }}
finally {
    # The app restarts a stopped engine, so it goes first.
    if ($app) { Stop-Process -Id $app.ProcessId -Force -ErrorAction SilentlyContinue }
    if ($info) {
        try { Invoke-RestMethod -Method Post -Uri "$($info.baseUrl)/api/v1/engine/shutdown" -Headers @{ Authorization = "Bearer $($info.token)" } | Out-Null }
        catch { Stop-Process -Id $info.pid -Force -ErrorAction SilentlyContinue }
        try { Wait-Process -Id $info.pid -Timeout 15 -ErrorAction SilentlyContinue } catch { }
    }
    if (-not $dev.HasExited) { Stop-Process -Id $dev.Id -Force -ErrorAction SilentlyContinue }
    Remove-Item $dataRoot -Recurse -Force -ErrorAction SilentlyContinue
}
