# Youtube İndirgeç

A Windows download manager for YouTube: a headless engine (`YoutubeDownloadHelper.Engine.exe`) and a WPF app
(`YoutubeDownloadHelper.exe`). The design is in [`docs/PLAN.md`](docs/PLAN.md); how to build and test is in
[`CLAUDE.md`](CLAUDE.md).

## Installing

1. Download `YoutubeDownloadHelper-win-Setup.exe` from the latest
   [release](https://github.com/a98c14/youtube-download-helper/releases/latest) and run it. It installs for your user
   only (no admin) and adds "Youtube İndirgeç" to the Start menu and the desktop. The app updates itself.
2. The installer is not code-signed, so Windows SmartScreen may block it: click **More info → Run anyway**
   (Turkish Windows: **Ek bilgi → Yine de çalıştır**).

Uninstall from Settings → Apps → Installed apps → Youtube İndirgeç. Your queue, history and settings stay in
`%LOCALAPPDATA%\YoutubeDownloadHelperData` and come back after a reinstall; delete that folder to remove them.

## Releasing

`./scripts/Build-Release.ps1 -Version 1.2.3` builds the installer locally into `artifacts/release/`. To publish,
push a tag `v1.2.3`: the Release workflow builds, tests, packs and creates a **draft** release with the installer and
the update feed. Check it, then publish the draft; installed apps update from published releases only. Running the
workflow by hand (Actions → Release → Run workflow) is a dry run that keeps the packages as a workflow artifact.

## Driving the engine with curl

The engine listens on `127.0.0.1` only and writes its address and a per-start token to
`%LOCALAPPDATA%\YoutubeDownloadHelperData\engine.json` (PLAN.md §6.1). Every request needs the token; requests with
an `Origin` header are refused. The OpenAPI document is at `/openapi/v1.json`.

```powershell
$engine = Get-Content "$env:LOCALAPPDATA\YoutubeDownloadHelperData\engine.json" | ConvertFrom-Json
$api = "$($engine.baseUrl)/api/v1"
$auth = "Authorization: Bearer $($engine.token)"
```

Add videos (URLs or YouTube video IDs; each one is reported as `added`, `duplicate` or `invalid`):

```powershell
'{"urls":["https://www.youtube.com/watch?v=dQw4w9WgXcQ"],"videoIds":["jNQXAC9IVRw"],"presetId":"720p"}' |
    curl.exe -s -H $auth -H "Content-Type: application/json" --data-binary '@-' "$api/items"
```

Look at a URL before adding it: a video's metadata, or a playlist's or channel's entries, each with `duplicate`
(`queued` / `downloaded`) when it is already there. Add a whole playlist or channel with `expandPlaylists`, or only
the videos you picked by their `videoId`:

```powershell
'{"url":"https://www.youtube.com/@channel/videos","limit":50}' |
    curl.exe -s -H $auth -H "Content-Type: application/json" --data-binary '@-' "$api/resolve"
'{"urls":["https://www.youtube.com/playlist?list=PL..."],"expandPlaylists":"all"}' |
    curl.exe -s -H $auth -H "Content-Type: application/json" --data-binary '@-' "$api/items"
```

List the queue (`state`, `search`, `cursor` and `limit` are optional), and look at one item:

```powershell
curl.exe -s -H $auth "$api/items?state=queued,downloading"
curl.exe -s -H $auth "$api/items/1"
curl.exe -s -H $auth "$api/history?search=rick"
```

Pause and resume an item, or the whole queue:

```powershell
curl.exe -s -X POST -H $auth "$api/items/1/pause"
curl.exe -s -X POST -H $auth "$api/items/1/resume"
curl.exe -s -X POST -H $auth "$api/queue/pause"
curl.exe -s -X POST -H $auth "$api/queue/resume"
```

Follow the events (server-sent events; `-N` turns off buffering). Pass the `sequence` from `GET /items` as
`Last-Event-ID` to get every change after that snapshot:

```powershell
curl.exe -s -N -H $auth -H "Last-Event-ID: 42" "$api/events"
```

```
id: 43
event: item.progress
data: {"itemId":1,"progress":{"phase":"downloading","downloadedBytes":1048576,"totalBytes":4194304,...}}
```

Stop the engine (running downloads go back to the queue and continue at the next start):

```powershell
curl.exe -s -X POST -H $auth "$api/engine/shutdown"
```

## UI development

Run the app against an engine that uses `YoutubeDownloadHelper.FakeYtDlp` instead of yt-dlp, ffmpeg and Deno, in a
data folder of its own (`%TEMP%\YoutubeDownloadHelper.Dev` by default; the real one is never touched):

```powershell
./scripts/Start-DevApp.ps1                       # builds Debug first
./scripts/Start-DevApp.ps1 -Configuration Release -NoBuild
```

The script starts the engine with the fake tools, points its download folder into the dev data folder, and starts
the app with:

| Argument | Effect |
|---|---|
| `--data-root <folder>` | The app reads the engine's discovery file and writes its logs and `app.json` there; an engine it starts gets `--Engine:DataRoot=<folder>`. |
| `--engine <exe>` | The engine the app starts (by default `YoutubeDownloadHelper.Engine.exe` next to the app). |
| `--fake-tools <exe>` | An engine the app starts gets `--Engine:Tools:YtDlp`, `Ffmpeg` and `Deno` set to this executable. |
| `--minimized` | Starts minimized (the autostart entry uses it). |

Queue `https://fake.test/<scenario>` URLs to see downloads, failures and logins
(`tools/YoutubeDownloadHelper.FakeYtDlp/README.md`). Kill the engine process to see the app reconnect and restart it;
the app's log is `logs\app-<date>.log` in the data folder.
