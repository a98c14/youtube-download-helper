# Youtube İndirgeç — Design Plan

Status: **Draft v1** · Created 2026-10-27 · Supersedes the prototype in `.archive/` (not used as a reference)

Naming: **"Youtube İndirgeç"** is the only user-facing name (window titles, shortcuts, installer, toasts, tray).
Internally we use `YoutubeDownloadHelper` (projects, assemblies, namespaces `YoutubeDownloadHelper.*`, data folder,
Velopack pack ID, executables `YoutubeDownloadHelper.exe` and `YoutubeDownloadHelper.Engine.exe`) and
`youtube-download-helper` (repo). All of these live in `YoutubeDownloadHelper.Contracts.AppIdentity`; never derive
paths or IDs from the display name (it contains non-ASCII characters). The `YDH1 ` prefix on yt-dlp progress lines
(§5.4) is a wire marker, not a project name.

A Windows-native, qBittorrent-style download manager for YouTube (and other yt-dlp–supported sites), built
around a headless engine that any UI or program can drive. Primary differentiator: reliable downloads of
**members-only** and **Premium** content using the user's own logged-in account.

---

## 1. Goals

1. Queue-based downloading with a dense, familiar table UI (qBittorrent-like).
2. Members-only and Premium content via cookies, obtained **without manual copy-pasting**.
3. Robustness: errors are classified, retried with backoff, never lost on crash/reboot; partial downloads resume.
4. Usable by **non-technical friends**: installer, first-run wizard, plain-language errors, self-managing dependencies.
5. Self-maintaining: yt-dlp / Deno / ffmpeg update silently (with rollback); the app updates with user consent.
6. **Core fully separate from UI**: a headless engine with a public local API, so future UIs, a CLI, and other
   programs can queue downloads.

## 2. Non-goals for v1 (deferred, but the architecture must allow them)

| Deferred to v2+ | Notes for the architecture |
|---|---|
| Livestream recording (wait for start, `--live-from-start`) | State machine reserves `WaitingForStream` / `Recording`. v1 has no special handling: live/upcoming URLs go through the normal pipeline, and whatever yt-dlp does or reports is shown. |
| Subtitle files for players (sidecar `.srt`, embedding), a caption language setting, SponsorBlock | Presets are an engine-side abstraction, so options can be added without API breaks. Subtitles reuse the transcripts' caption step and job kind (§5.8). |
| Speed limits / schedules, concurrency UI | Scheduler already owns concurrency; limits plug into the runner's arguments. |
| `ydh` CLI, browser extension, LAN access | The HTTP API is the integration point; these are just clients. |
| Clipboard monitoring, drag & drop | UI-only features. |
| Multiple accounts | Auth store is single-account; schema keeps an `account_id` column to make migration easy. |
| Raw format picker | Presets only. |

## 3. Decisions log

| Area | Decision |
|---|---|
| Name | User-facing "Youtube İndirgeç"; internal `YoutubeDownloadHelper` (namespaces `YoutubeDownloadHelper.*`). |
| Stack | C# / .NET 10, WPF with the Aero (Windows 7) control theme plus an app theme, light only (§7.6). Windows 10 + 11, x64. |
| Process model | **Separate headless engine process** (`YoutubeDownloadHelper.Engine.exe`) + WPF client (`YoutubeDownloadHelper.exe`). |
| Transport | **Localhost HTTP (REST/JSON) + Server-Sent Events**, `127.0.0.1` only, bearer token. |
| Audience | Me + a few non-technical friends. One YouTube account per Windows user. |
| Cookies | Embedded WebView2 login in an isolated profile; cookies pushed to the engine; manual `cookies.txt` import as a fallback. |
| Input | Paste URLs into the Add dialog; playlists expand into a picker. |
| Watchers | Subscribe to a channel or playlist; new uploads (incl. members-only) auto-queue. |
| Quality | Presets only. |
| Extras (v1) | Embedded metadata, thumbnail, and chapters; a download archive that skips duplicates. |
| Transcripts | Optional `<video name>.transcript.md` from the video's own caption track (original language, manual over automatic), with a download or later for completed items (§5.8). |
| Files | `<Download folder>\<Channel>\<YYYY-MM-DD> - <Title>.<ext>`; per-watcher folder override. |
| Queue controls | Pause, resume, reorder. Concurrency fixed at 2 (settings file only). |
| Background | Tray icon, opt-in start with Windows, toast notifications. Exit stops the engine by default. |
| Updates | Tools update silently with rollback; app updates prompt first. Velopack + GitHub Releases (public repo). |
| yt-dlp channel | Stable by default; Settings toggle to switch to nightly (e.g. when stable misses a critical fix) and back. |
| Live/upcoming URLs | No special handling in v1: treated like any video; yt-dlp's behavior or error is shown. |
| Session longevity | **Keep the login alive as long as possible; re-login is the last resort.** Engine owns a single cookie lineage: yt-dlp writebacks merged in, periodic keep-alive pings, periodic hidden-browser refresh, one-step rollback (§5.7). |
| UI language | Turkish (default) and English from day one; switchable in Settings. The engine API is language-neutral (codes + args) (§7.5). |
| "Best" preset | yt-dlp's default format selection and container choice (simplest). |
| Plan location | This file. |

---

## 4. Architecture

### 4.1 Process model

```
┌─── YoutubeDownloadHelper.exe (WPF) ────┐        ┌───── YoutubeDownloadHelper.Engine.exe (headless) ─────┐
│ Main window · tray · toasts            │  HTTP  │ API layer (Kestrel, 127.0.0.1, bearer token)          │
│ WebView2 login window                  │ ─────> │   └─> Core application services                       │
│ Velopack app-update prompts            │  SSE   │        Queue actor · Scheduler · Job runner           │
│ Engine supervisor (start/restart)      │ <───── │        Watchers · Tool manager · Auth store           │
└────────────────────────────────────────┘        │        SQLite (single writer)                         │
                                                  │   └─> yt-dlp.exe / ffmpeg / deno  (in a Job Object)   │
Other programs / future CLI ───── HTTP ─────────> └───────────────────────────────────────────────────────┘
```

Hard rules:
- **Only the engine touches `state.db`, the tools, and the stored cookies.** Clients use the API only.
- **The engine is single-instance per Windows user** (named mutex). A second engine exits immediately, with exit
  code 3 (`EngineExitCodes.AlreadyRunning`), before it touches the data folder. The mutex is
  `Global\YoutubeDownloadHelper.Engine.<user SID>.<hash of the data folder>`, created with a user-only ACL: it spans
  the user's sessions, and an engine run against another data folder (`--Engine:DataRoot`, development and tests)
  does not count.
- **The WPF project never references `Core`.** It depends only on `Contracts` + `Client`. An architecture test enforces this.

### 4.2 Solution layout

```
YoutubeDownloadHelper.slnx
global.json        SDK 10.0.403 (latestFeature), test runner Microsoft.Testing.Platform (xUnit v3).
src/
  YoutubeDownloadHelper.Contracts/  net10.0. DTOs, enums, event types, API route constants, AppIdentity.
                                    No dependencies. Shared by engine + .NET clients.
  YoutubeDownloadHelper.Core/       net10.0-windows. Engine logic: queue actor, state machine, scheduler, runner,
                                    classifier, watchers, tools, auth store, persistence (EF Core + SQLite).
                                    No ASP.NET, no UI.
  YoutubeDownloadHelper.Engine/     net10.0-windows, Web SDK WinExe → YoutubeDownloadHelper.Engine.exe. Generic
                                    host, Kestrel minimal-API endpoints → Core services, SSE, discovery file,
                                    single-instance mutex, logging.
  YoutubeDownloadHelper.Client/     net10.0. Typed .NET API client (HttpClient + SSE reader, reconnect/resync),
                                    discovery-file checks, and an observable store (queue, blocks, tools, login, watchers,
                                    connection state) that the view models bind to. It finds the engine through
                                    `IEngineLocator`, which the app's engine supervisor implements (§7.4).
  YoutubeDownloadHelper.App/        net10.0-windows10.0.19041.0, WPF → YoutubeDownloadHelper.exe
                                    (CommunityToolkit.Mvvm): windows, view models, tray, toasts, WebView2 login,
                                    engine supervisor, Velopack integration.
tests/
  YoutubeDownloadHelper.Core.Tests/    Unit tests: state machine, classifier, retry policy, argument builder,
                                       watcher diffing.
  YoutubeDownloadHelper.Engine.Tests/  API integration tests via ASP.NET TestServer + fake yt-dlp.
  YoutubeDownloadHelper.Client.Tests/  API client tests (SSE reconnect/resync) against the real engine on a
                                       TestServer with fake yt-dlp, behind a test handler that drops connections.
  YoutubeDownloadHelper.App.Tests/     View-model, supervisor and localization tests against a fake engine (an HTTP
                                       handler serving the API and the event stream) and fake process launches.
  YoutubeDownloadHelper.ArchTests/     Dependency-rule tests (App ↛ Core, Core ↛ ASP.NET, etc.).
tools/
  YoutubeDownloadHelper.FakeYtDlp/  Console app that mimics yt-dlp output/exit codes per scenario (progress, auth
                                    error, 429, extractor failure, disk full, slow, hang). Used by integration tests
                                    and for UI development.
```

Core and Engine target `net10.0-windows` because Job Objects, DPAPI, file ACLs and named mutexes are Windows-only.
Test projects use the TFM of the project under test; `Client.Tests` is `net10.0-windows` because it hosts the engine.

References: App → Contracts + Client only. Engine → Core + Contracts. Core → Contracts (Core may use Contracts
types such as enums, codes and the DTOs it returns; EF entities never become Contracts types). Client →
Contracts. Test projects may reference anything. The architecture tests check this against the restore graph,
transitive references included.

Build conventions: central package management (transitive pinning, no lock files), nullable enabled, warnings as
errors, `Directory.Build.props`. Details and code organisation: `CLAUDE.md`.

### 4.3 Engine internals

**Concurrency model:** one **queue actor** (a single-reader `Channel<Command>`) owns all queue state in memory
and is the only component that mutates items. API calls, job workers, watchers, and the tool manager send it
messages. This removes a whole class of race conditions (the prototype's cleanup bugs are the cautionary tale).
After each state transition the actor persists to SQLite (item + `item_events` row, one transaction), then
publishes on the internal event bus, which numbers every event (the SSE `id`, §6.3). Progress stays in memory;
only the size estimate is checkpointed, at most every 10 s per item. The scheduler stops a running job when it
sees its item leave a running state.

**Scheduler** (`Core/Scheduling/Scheduler.cs`): picks the next `Queued` item by position when a slot is free (the
`Concurrency` setting, 2). Adds a random 5–20 s delay between consecutive YouTube job starts (YouTube by extractor,
or by host before resolving) to reduce bot-detection risk; the next item waits for it rather than being skipped.
Honors queue-level blocks (below). One loop decides: it runs after every queue event (progress excepted), when a
job ends, and when its next timer is due (retry timers, tool-fix deadlines, block rechecks), at least every 30 s,
on an injectable `TimeProvider`. A job is resolve → archive check (`Skipped` unless forced) → free-space and
collision checks → download, with progress posted to the actor in order. A job ends when its item leaves a running
state; on engine shutdown the scheduler's stop kills running jobs and puts their items back in `Queued` (reason
`engine.stopped`), keeping the partial files. Later features plug in through narrow seams with no-op defaults:
`IJobCookieProvider` (the per-job cookies file, called before a job's first run, and once after its last run:
before the item's final transition, which may delete the work folder, or when the job is stopped),
`IAuthVerificationTrigger` (on `WaitingAuth`), `IToolUpdateTrigger` (on `WaitingToolFix`, at most hourly) and
`IToolHealth` (the `ToolsMissing` block).

**Queue-level blocks:** conditions that stop new starts without failing items, each shown in the UI status bar:
`PausedByUser`, `WaitingForNetwork` (3 network failures in a row → probe connectivity every 15 s, resume
automatically; a probe or any completed job lifts it), `DiskFull` (free space on the work folder's or the
destination's drive below the item's estimated size + 500 MB, checked before a job starts and after resolving, or a
disk-full error; rechecked every 30 s, and after an error the fullest drive must also gain the margin),
`ToolsMissing` (first run, or a broken install that is being repaired). An item that hits a block goes back to
`Queued` with its retry count unchanged (the error code is the event's reason). Raising or lifting a block (other
than `PausedByUser`) publishes `QueueBlockChangedEvent` with a `queue.block.*` message code.

---

## 5. Queue item lifecycle

### 5.1 States

```
          Paused <─ Pause (from Queued, running or waiting states)
            │
          Resume
            ▼
 Added ─> Queued ─> Resolving ─> Downloading ─> PostProcessing ─> Completed
            ▲  ▲         │            │               │
            │  │         └──────┬─────┴───────────────┘
            │  │                ▼
            │  │        (error classifier)
            │  └─ timer ── WaitingRetry      ← transient (network, 5xx, 429, unknown)
            │  └─ login ── WaitingAuth       ← auth required/expired
            │  └─ update ─ WaitingToolFix    ← extractor broken (yt-dlp update triggered)
            └──── Retry ── Failed            ← permanent (removed/private/geo) or retries exhausted
                           Skipped           ← already in the archive (unless forced)
 Removed (from any state; file deleted or left untracked; out of the queue, history and archive)
 Seen (watcher bookkeeping: a video it saw but did not queue; Added → Seen only; never downloaded, out of the queue and history)
 Reserved for v2: WaitingForStream, Recording
```

- **Resolving:** `yt-dlp -J --no-playlist` fetches metadata: title, channel, upload date, duration, availability
  (`public` / `subscriber_only` / `premium_only` / `needs_auth`), `live_status`, size estimate, and the final filename.
  `live_status` is stored and shown as a badge, but **does not change behavior in v1**. A live URL is downloaded
  however yt-dlp handles it (records from "now" until the stream ends); an upcoming one fails with yt-dlp's own
  message, run through the normal classifier. Known v1 limitation: pausing a live recording cannot resume it.
- **Pause:** kills the yt-dlp process tree and keeps the partial files; the item waits in `Paused`, keeping its
  place. **Resume** puts it back in `Queued`, and the next run continues the download.
- **Pause all** (the `PausedByUser` queue block): no job starts, and running items go back to `Queued` with
  reason `queue.paused`, so "Resume all" just lifts the block. It is held in memory only: the queue runs again
  after an engine restart.
- **Crash recovery:** at engine start, items in `Resolving`/`Downloading`/`PostProcessing` go back to `Queued`
  (the event's reason says why) and resume from their partial files. Orphaned work folders with no matching item are cleaned up.
- Every transition is written to `item_events` (timestamp, from, to, reason, error category), which
  powers the details pane and diagnostics.

### 5.2 Error classification and retry policy

One classifier maps the yt-dlp exit code and `ERROR:` lines to a category and a stable code (`error.<category>.<reason>`,
listed in `Contracts.Errors.ErrorCodes`). Its patterns live in one file (`Core/Errors/ErrorPatterns.cs`), are matched
ordinal-ignore-case in priority order, and are tested against stderr fixtures (captured from real yt-dlp where
possible; each fixture notes its source). A few patterns also read `WARNING:` lines, because signature and JS-runtime
failures only warn and then fail with "Requested format is not available".

| Category | Examples | Action |
|---|---|---|
| Transient | timeouts, connection reset, DNS, HTTP 5xx, HTTP 429 (and YouTube's "try again later"), HTTP 403, fragment failures | `WaitingRetry` with backoff **30 s → 2 m → 10 m → 30 m**, ±20% jitter, then `Failed` |
| Auth | "members-only", "join this channel", "sign in to confirm your age", Premium-only, bot check while logged in | `WaitingAuth`; trigger an auth verification; prompt "Log in again" if the cookies are invalid |
| Unavailable | removed, private, copyright claim, geo-blocked, upcoming live/premiere, HTTP 404, unsupported URL | `Failed` immediately, with a plain-language reason |
| Tool broken | "Unable to extract…", signature/nsig/n-challenge failures, JS runtime or ffmpeg missing, rejected options, a crash exit code | `WaitingToolFix`; force a yt-dlp update check (at most once per hour); requeue after an update, else `Failed` after 24 h (the deadline is the item's `next_attempt_at`) |
| Local I/O | disk full, access denied, path too long | Disk full → the item goes back to `Queued` (not failed) and the queue block `DiskFull` is raised; others → `Failed` with an actionable message |
| Unknown | anything else | Treated as transient, at most 2 retries (the retry count is shared with transient errors) |

Every failure shows a **friendly message** with a "Details" expander containing the raw yt-dlp output.

### 5.3 Presets

Presets live in the engine (`PresetId` → yt-dlp format/sort/merge arguments, `Core/Presets/PresetRegistry.cs`);
clients only see IDs (`Contracts.Presets.PresetIds`) and localizable names (`preset.<name>` codes in `PresetCodes`).

| ID | Preset | Intent | yt-dlp arguments |
|---|---|---|---|
| `best` | Best quality (default) | yt-dlp's default format selection and container (no custom sort): highest quality available, including Premium formats when logged in; output may be MKV (with `--embed-thumbnail`, yt-dlp turns a WebM merge into MKV) | none (yt-dlp's `bv*+ba/b` and default sort) |
| `1080p` | 1080p | ≤1080p, prefers MP4/H.264 for compatibility with any player | `-S res:1080,vcodec:h264,acodec:aac --merge-output-format mp4` |
| `720p` | 720p | ≤720p, MP4 | `-S res:720,vcodec:h264,acodec:aac --merge-output-format mp4` |
| `audio-m4a` | Audio (M4A) | Best audio, no re-encode | `-f "ba[ext=m4a]/ba/b" -x --audio-format m4a` |
| `audio-mp3` | Audio (MP3) | Best audio converted to MP3 | `-f "ba/b" -x --audio-format mp3 --audio-quality 0` |

- **Video presets** sort rather than filter: `res:N` takes the largest resolution up to N (the smaller dimension, so
  portrait Shorts count too) and falls back to the smallest one above N instead of failing; then H.264 video and
  AAC audio win over VP9/AV1 and Opus at the same resolution. The merge goes into MP4 either way.
- **Audio (M4A):** YouTube's AAC stream is downloaded as `.m4a`; `-x` then only stream-copies it. It re-encodes
  only when a video has no M4A audio at all (the `ba`/`b` fallbacks).
- **Audio (MP3):** VBR quality 0 (LAME `-V0`), the best MP3 quality.

The argument-builder snapshot tests (`tests/…Core.Tests/Runner/Snapshots/`) pin these strings; change both together.

### 5.4 yt-dlp runner

- Every invocation runs inside a **Windows Job Object** (`KILL_ON_JOB_CLOSE`), so yt-dlp and its ffmpeg children
  die with the engine. Cancel or pause kills the whole tree. The process is created suspended and joins its job
  before it runs (`Core/Runner/JobObjectProcess.cs`), so no child can start outside the job, and it inherits only
  its three pipe handles. The runner (`YtDlpRunner`) reports how a run ended (exit code, cancelled, final path,
  `ERROR:`/`WARNING:` lines, output tail) and leaves classification (of the exit code and the tail) to the
  scheduler; a cancel returns a result instead of throwing.
- Fixed arguments on every run: `--ignore-config` (the user's global yt-dlp config can never interfere),
  `--no-playlist` for single items, `--newline`, `--progress` (required: `--print` implies `--quiet`, which
  otherwise hides all progress), `--progress-delta 0.25`, machine-readable `--progress-template`s for `download:`
  and `postprocess:`, and `--print` lines for `before_dl:` (format plan) and `after_move:` (final path). Also a
  private `--cache-dir` (`data\cache\yt-dlp\`), `--ffmpeg-location <ffmpeg>`, `--js-runtimes deno:<managed deno.exe>`,
  `--embed-metadata --embed-thumbnail --embed-chapters`, `--encoding utf-8`, `--cookies <job file>` when the job
  has cookies, and `--` before the URL (a URL can never be read as an option).
- **Command builder** (`Core/Runner/YtDlpCommandBuilder.cs`): every command line comes from one place, as an
  `ArgumentList` (never a joined string) plus the executable. Besides downloads it builds the resolve
  (`-J --no-playlist`), flat listings (`--flat-playlist -J --playlist-end N`, 30 by default) and the auth
  verification (a flat listing of the subscriptions feed with `--playlist-end 1`, always with cookies). The
  `--ignore-config`, encoding, cache, ffmpeg, Deno and cookies options go on all of them. Tool paths come from an
  `IToolLocator` snapshot taken once per command, so the executable and its arguments always match; until the
  tool manager (§5.6) replaces it, a configured locator uses `tools\<tool>\<tool>.exe` or configured overrides.
- **Machine-readable lines** (M0 spike, `docs/spikes/progress-and-paths.md`; exact strings there): prefix `YDH1 `
  + one JSON object with kind `k` = `plan` | `dl` | `pp` | `moved`. `%(…)j` escapes non-ASCII, so these lines are
  pure ASCII. `pp` lines arrive on **stderr** and the others on stdout, so the runner parses both streams. Lines
  without the prefix are raw output (`WARNING:`/`ERROR:`) for the classifier. The final path comes from `moved`.
- **Encoding:** `--encoding utf-8` is required. Without it `yt-dlp.exe` writes cp1252 and silently drops `İ`, `ı`,
  emoji and CJK from raw output; `PYTHONUTF8` / `PYTHONIOENCODING` have no effect on the exe. Both streams are
  decoded as UTF-8 (with replacement). Inherited `PYTHON*` variables are removed from the child environment.
- **Paths:** temporary/partial files go to `data\work\<itemId>\` (`-P temp:`); the finished file moves to the
  destination (`-P home:`), with the output template `%(channel)s\%(upload_date>%Y-%m-%d)s - %(title)s.%(ext)s`.
  The destination is the download folder, or the item's folder override (from the Add dialog or its watcher) when
  it has one; the `<Channel>` subfolder is created inside either, and a relative override is taken as relative to
  the download folder. If the destination filename already exists, the engine adds ` [<videoId>]` to the output
  template (`… - %(title)s [%(id)s].%(ext)s`).
  The engine checks this **before** starting yt-dlp: when the final file already exists, yt-dlp skips the
  download, re-runs the embeds and reports success (M0 spike). The resolve before a download uses the download's
  `-P`/`-o` and format arguments, so the `filename` in its JSON is the predicted final path; its extension is the
  downloaded one (a conversion, remux or the MKV thumbnail fallback can change it), so the check compares names
  without the extension (`DestinationCheck`). `moved` without any `dl` line is still reported as "already present".
- Progress lines are parsed and coalesced into **at most 4 updates per second per item**. Progress is kept in
  memory only; the DB stores the size estimate and, at the end, the final size. A snapshot has a phase
  (`Preparing`, `Downloading`, `Processing` with the post-processor's name, `Moving`, `Done`), byte counts, speed,
  ETA and a fraction (null when unknown, e.g. a live stream). The throttle sends the first update at once and holds
  a later one until 250 ms have passed, replacing it with newer ones, so the latest phase is delayed but never lost.
- The last 200 lines of output are kept per run (DB, on the `item_events` row that ends the run) for the details
  pane, excluding `dl` progress lines;
  full logs go to `logs\jobs\<itemId>-<attempt>.log`, appended to, so an attempt's resolve and download share one
  file (runner notes are `# ` lines).
- **Our own archive** in SQLite (key: `extractor + video id`, matching yt-dlp's archive format) replaces
  `--download-archive`, so the archive is queryable and shared with watchers and the Add dialog. It is not a
  table: a video is archived while an item for it is `Completed`. Removing the item takes it out of the archive.

### 5.5 Watchers

```
Watcher { id, url, channelId, playlistId?, title, kind (Channel|Playlist),
          include: { Videos, Shorts, PastStreams, MembersOnly },
          presetId, folderOverride?, intervalMinutes (default 60, min 30, max 1 week),
          enabled, createdAt, backfill (None | LastN, N ≤ 30), lastCheckedAt, lastError { code, args, message }?,
          needsLogin, seededTabs (internal) }
```

- **Create** (`POST /watchers`): the engine resolves the URL (a flat listing of its first entry). A listing whose id
  is its `channel_id` is a channel (a channel URL, or one of its tabs: the tab is dropped from the stored URL);
  another listing is a playlist; a video is refused (`watcher.notChannelOrPlaylist`), and so is a channel or
  playlist that already has a watcher (`409` `watcher.alreadyWatched`). The first poll runs at once.
- **Poll:** `yt-dlp --flat-playlist -J --playlist-end 30` (`UrlResolver.ListAsync`, with the resolve cookies) for
  each included source of a channel: the URL plus `/videos`, `/shorts`, `/streams` (only finished streams,
  `was_live`), and the members-only uploads playlist `<host>/playlist?list=UUMO<channel id without UC>` when logged
  in (status not `NotLoggedIn`/`Expired`). The URL's query is kept on all of them. A playlist watcher lists the
  playlist itself (its first 30 entries) and ignores `include`. Sources are listed one after the other; one that fails
  does not fail the others, and the first failure is the watcher's `lastError`.
- **Candidates:** video entries with an extractor and id. Streams that are live, upcoming or still processing
  (`is_live`, `is_upcoming`, `post_live`) are left out, not recorded, so a later poll picks them up once they are over.
- **Diff** (`Core/Watchers/WatcherDiff.cs`, pure): a candidate is queued only if no item exists for it
  (`extractor + video id`) in any state, `Removed` and `Seen` included, so a video the user removed is not queued
  again. Each source remembers whether it was listed before (`seededTabs`). A source's first successful listing
  inserts its entries as `Seen` items (with the watcher's id and preset), so the back catalog is not downloaded;
  except on the watcher's first poll with backfill = LastN, which queues the N newest of them (ranked by their place
  in their source, ties in source order; a video that already has an item counts as one of the N). There is no
  separate seen table. A source included later is seeded the same way, without backfill; a source left out forgets
  that it was seeded. A video also listed by a seeded source is new. The queue actor looks up the known videos and
  adds the new ones in one step (`QueueActor.AddUnlessKnownAsync`), so a concurrent add cannot duplicate one.
  Deleting a watcher (also through the actor) keeps its items, `Seen` ones included, with `watcher_id` cleared.
- New items are queued oldest first, with the watcher's preset and folder (read when the poll is applied).
- **Schedule** (`WatcherSchedule`, in memory): a watcher is due its interval after its last poll plus up to 10% of
  it at random (a new one at once). Polls run one at a time, with a random 20–90 s gap between two polls of any
  watchers, so watchers due together are staggered; the first poll after an engine start waits for a gap too. A
  disabled watcher does not poll on its own. While yt-dlp is missing a poll is retried after 1 minute and records
  nothing.
- **Members-only access:** when the user is not logged in, or the members-only playlist fails with an Auth error or
  "The playlist does not exist" (how YouTube shows it to non-members), the watcher is marked "needs login"; that is
  not a `lastError` and the rest of the check goes on. An Auth error also asks for a cookie verification. When the
  cookies become `Valid`, watchers that need login are due at once (after the gap).
- **"Check now"** (`POST /watchers/{id}/check`, `202`) runs a poll as soon as no other poll runs, skipping the gap,
  for a disabled watcher too.
- Events: `watcher.updated` (created, changed, or a poll changed its status), `watcher.removed`, and
  `watcher.checked` with the ids of the items queued (after their `item.added`); a check that queued items also
  causes `notify` `notify.watcher.newItems` (args `watcherId`, `title`, `count`).
- Known limit: a playlist that adds videos at its end (rather than the top) shows only its first 30 entries, so later
  additions are not seen; channel tabs and uploads playlists list newest first.

### 5.6 Tool manager

Manages **yt-dlp**, **Deno** (yt-dlp's JS runtime for YouTube challenges), and **ffmpeg/ffprobe** (yt-dlp's
FFmpeg builds).

- Layout: `tools\<tool>\<version>\…`; the "current" and "previous" versions are recorded in the DB, with no
  symlinks. A version is never replaced in place, so swapping is safe while jobs run: running jobs keep the
  old binary and new jobs get the new one.
- Install/update: download from GitHub releases → **verify the published SHA-256 checksum** → extract to the
  version folder → **smoke test** (`--version`; yt-dlp also simulates a stable public video when the network is
  up) → atomically switch "current" → garbage-collect versions that are neither current, previous, nor in use.
  - Sources (latest release, Windows x64): `yt-dlp/yt-dlp` `yt-dlp.exe` with `SHA2-256SUMS`; `denoland/deno`
    `deno-x86_64-pc-windows-msvc.zip` with `<asset>.sha256sum` (PowerShell `Get-FileHash` format); `yt-dlp/FFmpeg-Builds`
    `ffmpeg-master-latest-win64-gpl.zip` with `checksums.sha256` (only `ffmpeg.exe` and `ffprobe.exe` are kept). The
    version is the tag (Deno without its `v`); FFmpeg-Builds always tags `latest`, so its version is the release's UTC
    publish time (`yyyy-MM-dd-HHmm`). All HTTP goes through `IToolReleaseFeed`; tests use a fake feed.
  - Each install is staged in `tools\.staging\<tool>-<guid>\` (download, verify, extract, smoke test there) and only
    then renamed to `tools\<tool>\<version>\` (same volume, so atomic): a version folder is always complete. "Current"
    switches in one `tools` row update. Whatever an interrupted install leaves in `.staging` is deleted at the next
    start, and a complete version folder whose switch never committed is reused, not replaced. Reinstalling the
    current version because it is broken first moves the broken folder out of the way.
  - The yt-dlp simulate step (`--simulate` of "Me at the zoo", `jNQXAC9IVRw`, with the current ffmpeg and Deno) is
    skipped while ffmpeg or Deno is not installed, and a failure counts only when the network probe says the network
    is up. On a new release it rejects the install; on the current version see Rollback below.
  - A tool's channel and its previous version's channel are both in its `tools` row, so a rollback restores both.
- Schedule: update checks at startup and every 24 h (an hour after a check that could not reach the feed), plus forced
  checks: on tool-broken errors (yt-dlp only: a health check with smoke tests, then an update check; the scheduler asks
  at most once per hour), on `POST /tools/check` (every tool, in the background), and on a channel switch. An update
  installs the feed's latest when it is newer than the current version on the same channel (versions compare by
  their `.`/`-`-separated parts, numerically where both are numbers). Every successful update, repair or rollback
  requeues the items in `WaitingToolFix`.
- **yt-dlp channel** (Settings → Updates): **Stable** (default) or **Nightly**, from the separate
  `yt-dlp/yt-dlp-nightly-builds` releases. Switching installs the latest build of the chosen channel right away
  (same verify/smoke-test path). Switching from nightly back to stable is an intentional *downgrade* by version
  number, so the comparison is per channel, never "newer wins". The setting text explains when to use nightly:
  "only if downloads are broken and a fix hasn't reached Stable yet".
- **Rollback:** automatic when the smoke test fails; manual "Roll back yt-dlp" in Settings → Updates.
  - Automatic: a health check with smoke tests (startup, forced) that finds the current version failing `--version` or
    the simulate step switches to the previous version if that one passes the same test. Otherwise a version that does
    not run is reinstalled, and one that runs but cannot simulate stays current (the next update may fix it; blocking
    the queue would not). A missing binary is always reinstalled.
  - Both kinds swap current and previous, and record the version left as skipped: update checks do not install it
    again until a newer release comes out (a repair that has no other option may). Manual rollback
    (`POST /tools/{tool}/rollback`) only needs the previous version to pass `--version`.
- **GC:** after every check, version folders that are neither current, previous, nor used by a running yt-dlp process
  are deleted. The runner holds a lease on its command's tool snapshot (`IToolUsage`) while the process runs; a
  folder still in use is deleted by a later check.
- Health check at startup: if a binary is missing (e.g. quarantined by antivirus) → queue block `ToolsMissing`
  and reinstall.
  - The startup check also smoke-tests each current version. Between checks, the scheduler's `ToolsReady` poll (every
    pass) notices a binary that vanished and asks for a repair. A failed install (e.g. offline at first start) is
    retried after 1, 5, 15, 30, then every 60 minutes. A repair requeues the items in `WaitingToolFix`.
  - A tool with an `Engine:Tools:<Tool>` path override (development, FakeYtDlp) is not managed: never installed, ready
    while its file exists.
  - Install progress and results go on the event bus (`ToolInstallProgressEvent`, `ToolInstalledEvent`,
    `ToolInstallFailedEvent` with a `tool.install.*` code, `ToolHealthChangedEvent`).
- PO-token provider plugin: **not planned**. The M0 spike confirmed that cookies + Deno are enough (yt-dlp
  2026.10.26, members-only download, no PO-token warnings; `docs/spikes/webview2-login.md`). If that changes,
  the tool manager gains a "plugin" tool type.

### 5.7 Auth (cookies)

**Login flow (UI side):**
1. The user clicks **Log in to YouTube** (wizard or Settings → Account). `YoutubeDownloadHelper.exe` opens a WPF window with
   WebView2, using a **dedicated user-data folder** (`data\webview-profile\`, separate from the user's real browser).
   The status bar's "Log in" link and the "login expired" toast open the same window. One WebView2 uses the profile
   at a time (the login window waits for a running browser refresh, point 4 below), and the window starts by deleting
   any cookies left in it, so the detection below never fires on an old session.
2. It navigates to the Google sign-in page with `continue=https://www.youtube.com`. The user signs in normally
   (2FA, passkeys, etc. are handled by Google's own pages). Google may insert interstitials (e.g. "add recovery
   options" on `gds.google.com`), so the window must not assume a fixed page sequence. The default WebView2 user
   agent works; no override is needed (M0 spike, `docs/spikes/webview2-login.md`).
3. The app detects that login finished when `CookieManager.GetCookiesAsync("https://www.youtube.com/")` returns
   both `LOGIN_INFO` and `SAPISID` on `.youtube.com`. It checks after every `NavigationCompleted` and on a short
   timer, then waits a few seconds for the redirect chain to settle.
4. It reads the cookies on `youtube.com` and its subdomains via `CoreWebView2.CookieManager` (deduplicated by
   domain + path + name), **closes the window** (no YouTube tab stays open, which avoids cookie rotation), deletes
   all cookies from the profile (`DeleteAllCookies()`, so the profile never holds a live copy of the session, see
   "Session longevity" below), and sends them to the engine: `PUT /api/v1/auth/cookies`. `.google.com` and
   country-domain cookies (e.g. `.google.com.tr`) are not stored: neither yt-dlp nor a browser refresh needs them,
   and a YouTube visit never rotates them (M0 spike, `docs/spikes/cookie-refresh.md`).
5. Fallback: **Import cookies.txt…** (Netscape format), via the same endpoint.

**Engine side:**
- Stores the cookies **encrypted with DPAPI** (CurrentUser) in `data\auth\cookies.bin`: every kept generation
  (below) in one blob, replaced atomically on each change. Only `youtube.com` cookies are stored, whatever the
  source (login, import, refresh). A file that can't be decrypted or read (another user, corruption) is moved to
  `cookies.bin.unreadable` and the engine starts logged out.
- For each job, writes a plaintext Netscape cookies file into that job's work folder (`work\<itemId>\cookies.txt`,
  shared by its resolve and download), created with a user-only ACL, passes it with `--cookies`, merges the writeback
  (point 2 below) and deletes it after the job. A resolve outside a job (`POST /resolve`, playlist expansion) gets
  `work\resolve-<guid>\cookies.txt` the same way. No file (the run goes without cookies) when the status is
  `NotLoggedIn` or `Expired`.
- Every generation change (login, import, log out, writeback merge) runs on the queue actor, so changes are
  serialized. A login, import or log out starts a new lineage: a writeback from a run that started before it is
  dropped (its cookies belong to a session that is gone). Each of them publishes `auth.changed`; storing new cookies
  also asks for a verification, and the `WaitingAuth` items are requeued once it passes (a jar that is not logged in
  would only send them back to `WaitingAuth`).
- **Verification:** see below; it doubles as the keep-alive ping.

#### Session longevity (goal: the user almost never has to log in again)

Google rotates session cookies: every YouTube page visit calls `accounts.youtube.com/RotateCookies`, which replaces
`__Secure-1PSIDTS` / `__Secure-3PSIDTS`. Google accepts only the **current value and the one it replaced**; one
rotation later the older jar is dead, however young it is (M0 spike, `docs/spikes/cookie-refresh.md`). That's why
exported cookies die when a browser tab stays open. yt-dlp never rotates them.
The design therefore has **exactly one cookie lineage**, owned by the engine. Every refresher starts from the
engine's latest jar and hands its result back, and nothing else (the WebView2 profile included) keeps a copy that
could rotate.

1. **Versioned jar.** The engine stores the jar as numbered *generations* (DPAPI-encrypted) and keeps the
   current one plus the last 3 known-good ones (known-good = passed verification), and the current one's
   rollback target (point 5 (b)). Every change creates a new generation through the queue actor, so updates are
   serialized. Each generation records its source, creation time, the generation it was based on and when it was
   last verified. Generations older than the last browser refresh hold a dead `*PSIDTS`; they are kept for
   diagnostics, not as rollback targets.
2. **Writeback merge (every yt-dlp run), three-way.** Each job gets the current generation, and the engine
   remembers which one. After the job exits, the engine reads the cookie file yt-dlp saved and takes **only the
   cookies whose value differs from the generation the job was given**, applying their value and expiry onto the
   engine's *current* jar. A whole-file "last writer wins" would let a job that started before a browser refresh
   write the pre-refresh `*PSIDTS` back. Guards:
   - never merge after an Auth-category failure;
   - never let a writeback blank the core login cookies on `.youtube.com`: `SID`, `HSID`, `SSID`, `APISID`,
     `SAPISID`, `__Secure-1PSID`, `__Secure-3PSID`, `__Secure-1PAPISID`, `__Secure-3PAPISID`,
     `__Secure-1PSIDTS`, `__Secure-3PSIDTS`, `LOGIN_INFO`;
   - ignore removals (yt-dlp drops expired cookies);
   - keep the stored attributes (yt-dlp loses every HttpOnly flag and saves some cookies as session cookies):
     take only value and expiry, and keep the stored expiry when yt-dlp saved the cookie as a session cookie;
   - when only the expiry changed, keep the later expiry (a job that started before a refresh can't shorten it);
   - skip cookies that have already expired;
   - skip `PREF` (yt-dlp rewrites it with `hl=en` / `tz=UTC`);
   - ignore cookies outside `youtube.com`.

   In practice a writeback only refreshes `SIDCC` / `__Secure-*PSIDCC` and some expiry dates. yt-dlp never
   changes a core cookie (M0 spike).
3. **Keep-alive ping (engine, every 6 h, even when idle).** The verification request (flat fetch of the
   subscriptions feed with the cookies) runs on a timer, and its writebacks are merged like a job's. The session
   stays "in use" during quiet periods, and the engine learns about expiry before a download hits it.
4. **Browser refresh (YoutubeDownloadHelper.exe, every 24 h and on demand).** Google's own page scripts rotate cookies in a way
   yt-dlp never does, so a real browser visit is the most faithful way to keep a session healthy. The UI runs
   it in the background while it's running, which is most of the time thanks to tray + autostart:
   - `POST /auth/refresh/begin` → the engine returns the current jar and a lease id, and **holds new cookie-using
     job starts** (lease, max 2 min; jobs that would run without cookies, because the login expired, are not held).
     Running jobs continue with their copies. One lease at a time (`409` `auth.refresh.inProgress`).
   - Hidden WebView2 (same isolated profile): `DeleteAllCookies()`, inject the jar via `CreateCookie` +
     `AddOrUpdateCookie` (Netscape has no SameSite: Secure → `None`, else `Lax`), load `youtube.com`, wait until
     the page is idle (~20 s; `RotateCookies` returns ~2–5 s after load), export the cookies, `DeleteAllCookies()`,
     dispose the WebView2. Confirmed in the M0 spike: the page stays logged in and rotates `*PSIDTS`.
   - `PUT /auth/refresh/complete` with the lease id and the new jar → the engine verifies it and keeps it only if
     verification passes (as a known-good `BrowserRefresh` generation based on the jar `begin` handed out). Either way
     it releases the lease. A lease that expires first is gone: a late `complete` answers `409` `auth.refresh.noLease`,
     and one after a login, import or log-out `409` `auth.refresh.superseded`. A rejected or lost result is safe: the stored jar is still the
     "previous" value, and the next refresh can start from it.
   - Each refresh moves the lineage, so a running job's cookie copy survives one refresh but not two. Refresh
     only on the schedule or on recovery, never in a loop.
   - Schedule (app side): 24 h after the last refresh, kept in `app.json` so the interval spans app restarts (the
     first one counts from the first start; an overdue one runs 1 min after start), and at once on
     `auth.refreshRequested`. A refresh never waits for the profile: while the login window holds it, the run is
     skipped (the login brings fresh cookies anyway). A run skipped before `begin` (no engine, not logged in, profile
     in use, no WebView2 runtime, `begin` refused) tries again after 15 min; once `begin` succeeded, the next run is
     24 h later whatever the outcome. The browser visit must end 10 s before the lease does; if it fails, the app
     sends no `complete` and the lease runs out. Failures are only logged.
5. **Recovery ladder before bothering the user.** When verification fails or a job hits an Auth error:
   (a) retry verification once, in case it was a transient glitch → (b) if the current generation came from a
   browser refresh (possibly followed by writebacks or pings, which never rotate `*PSIDTS`), roll back to the
   generation that refresh started from and verify (anything older is dead)
   → (c) ask the UI (`auth.refreshRequested` event) for a browser refresh, if a UI is connected (a client on the
   event stream), and wait up to 1 min for it to begin, then for its lease to end
   → (d) only then: status `Expired`, the `WaitingAuth` flow, and the "log in again" toast.
6. **Telemetry (local logs only):** each generation records its source (login / import / writeback / ping / browser
   refresh / rollback) and timestamps. Session lifetime and the recovery step that saved it are logged, so the
   intervals can be tuned in beta (6 h / 24 h are starting values).

Limits: Google can still end a session (password change, a security review, "sign out of all devices").
Then a re-login is unavoidable, but it stays one click.
- **Verification:** a flat fetch of `https://www.youtube.com/feed/subscriptions` with the cookies succeeds only
  when logged in. Runs at engine start (when cookies are stored), on login or import, on `POST /auth/verify`, every
  6 h (keep-alive ping), and after any Auth-category error (at most once per 10 min, so a burst of members-only
  failures causes one verification). Success is `Valid`; an Auth-category error is a failure, which starts the
  recovery ladder; anything else (offline, tools missing) is inconclusive: nothing changes and it runs again after
  5 min. The status lives in memory: `Unknown` after a restart until the start-up verification. `POST /auth/verify`
  answers `{ auth, recovering }` once it is done, or as soon as the ladder waits for a browser refresh
  (`recovering: true`; `auth.changed` follows). Valid cookies requeue the `WaitingAuth` items only when they were not
  valid before or the ladder brought them back: an item that fails with valid cookies (e.g. not a member) keeps
  waiting.
- Status: `NotLoggedIn` · `Valid` (with account name if obtainable; yt-dlp's flat listing of the feed does not show
  it, so v1 leaves it empty) · `Expired` · `Unknown`. When `Expired`,
  jobs run without cookies; members-only items land in `WaitingAuth`, the tray toast says "Your YouTube login
  expired — click to log in again", and a successful re-login requeues all `WaitingAuth` items. `Expired` is
  reached only after the recovery ladder below.
- "Log out" deletes the stored cookies **and** the WebView2 profile.

### 5.8 Transcripts

A transcript is a clean, readable `.md` of what a video says, next to the downloaded file, for reading or for an
LLM. It is **not** a subtitle file: sidecar `.srt` and embedding are the follow-up (§2), which reuses the caption
step and the job kind below. YouTube's transcript panel shows the same caption track yt-dlp downloads, so the engine
downloads that track (VTT) and writes the transcript itself. Spike #114: `docs/spikes/transcripts.md`.

**Track selection** (`Core/Transcripts/CaptionSelector.cs`, from the resolve JSON every download and transcript job
already runs; `CaptionListing` reads `language`, `subtitles`, `automatic_captions` and the formats'
`language_preference`):

- The **original language** is `language`; else the language of the format with `language_preference` ≥ 10 (the
  original audio track of a dubbed video); else that of the only `<lang>-orig` key; else that of the first manual
  track. None → no track.
- A **manual** track (`subtitles`) in that language wins: the exact tag first, else the same primary language
  (`en-US` ↔ `en`, `tr` ↔ `tr-KZrcWfPZoKc`), the first in yt-dlp's order (`CC1` before `DTVCC1`).
- Else the **automatic** `<lang>-orig` track (YouTube's untranslated speech recognition), matched the same way (a
  dubbed video has one `-orig` per audio track).
- Never another automatic key (translations, or HLS copies of manual tracks on old videos), never `all`, never more
  than one track. No language setting yet. No track → transcript `NotAvailable` (not an error). A manual track in
  another language is not used.
- A key's language drops `-orig` and YouTube's track id (`CaptionSelector.LanguageOf`: `tr-KZrcWfPZoKc` → `tr`,
  `es-419` stays).

**Caption options** (`YtDlpCommandBuilder.Captions`, snapshot-tested; only in the caption job, never in a download):
`--skip-download --ignore-no-formats-error -i` · `--write-subs` (manual) **or** `--write-auto-subs` (automatic), never
both · `--sub-langs <key>` (a full-match regex, so the key is escaped: `CaptionTrack.SubLangsPattern`) ·
`--sub-format vtt` · `-P subtitle:<work folder>` · `-o subtitle:captions.%(ext)s` (`YtDlpTemplates.CaptionOutput`).
Under `-i` a failed caption request is only `WARNING: Unable to download video subtitles for '<key>': …` (exit 0);
real errors still give `ERROR:` and exit 1. The engine turns that warning into an `ERROR:` line for the classifier.

**Files:** the caption lands at `<work folder>\captions.<key>.vtt` (`TranscriptFiles.CaptionPath`); the engine
reads that path and never `requested_subtitles` (its `filepath` is not where the file ends up). The transcript is
`<video name>.transcript.md` next to the video (`TranscriptFiles.PathFor`: the video's name without its extension),
UTF-8 without BOM, `\n` line endings; it replaces an existing one. The caption file is deleted after the
transcript is written (and the work folder with the item's other leftovers, §5.4).

**With a download** (`transcript: true` on the item): the download command is **unchanged** (no caption options, no
`-i`). When the download completes (`Completed`, as always), the engine queues the same caption job as for an existing
item (below). So a caption failure can never affect the download, and `-i` never hides a download error; the price is
one extra yt-dlp run (resolve + caption request) per video. A failed transcript is retried by that job's own policy;
"Get transcript" starts it over.

**For an existing item** (job kind `Transcript`): `POST /items/{id}/transcript` or the batch
`POST /items/transcript { ids[] }`, for `Completed` items only (also when it already has a transcript: "Get
again"). It runs a resolve (metadata and track choice, with the job's cookies) and then
`yt-dlp --skip-download --ignore-no-formats-error` with the caption options (format selection still runs with
`--skip-download`; the flag keeps a broken format from failing the job). It is a **scheduled job**: the same
concurrency limit (2) and queue blocks as downloads, picked only when no download is waiting, oldest request first.
Errors go through the classifier with the normal retry and backoff (transient → `Queued` again after the backoff,
auth → waits for login, tool broken → waits for a fix), using a transcript attempt counter of its own. The item's
`state` stays `Completed`; the archive and history are unaffected. The `.md` goes next to `file_path`; if the file
is gone, into the folder it was in.

**Transcript state** (per item, in the item DTO and its `item.*` events): `None` (not asked for) · `Queued` ·
`Fetching` · `Ready` (with the path) · `NotAvailable` (the video has no caption in its language) · `Failed` (with
`{ code, args, message }`). A download with `transcript: true` is `Queued` from when it is added; its caption job
starts after the download completes (`Fetching`, then `Ready` / `NotAvailable` / `Failed`). A download that fails
leaves it `Queued`, so a retried download still gets it; a skipped one (archive) goes back to `None`. A job waiting
after an error stays `Queued` with an internal `transcript_wait` (`Retry` / `Auth` / `ToolFix`) and its error set. Crash recovery puts `Fetching` back to `Queued`. `DELETE /items/{id}?deleteFiles=true`
deletes the transcript too.

**Settings and options:** setting `saveTranscript` (bool, default off) is the default of `transcript` on
`POST /items` and on watchers (`POST`/`PATCH /watchers`, applied to the items a watcher queues).

**UI:** the Add dialog and the watcher editor have "Save a transcript (text file for reading or AI tools)" under
the preset (from the setting; an existing watcher shows its own flag); Settings → Downloads has the group
"Transcripts and subtitles". The queue table's **Transcript** column is off by default (column chooser): an icon per
state (clock = queued, amber warning = queued after an error, refresh = fetching, green document = ready, crossed
circle = not available, red error = failed; none for `None`), the state in words as its tooltip. The row menu has
"Open transcript" (one `Ready` row) and "Get transcript" for the selected `Completed` rows that are not `Fetching`
(one batch request); it reads "Get transcript again" when every one of them already had one asked for. Details →
General shows a Transcript line when one was asked for: "Ready — Open · Show in folder", "Not available (this video
has no captions)", "Waiting: <error>", or "Failed: <error> — Try again".

**Parsing** (`Core/Transcripts/`, pure, tested on the spike's real captures):

- `VttParser`: cues with their timings (`hh:mm:ss.ttt` or `mm:ss.ttt`), header, `NOTE`, `STYLE` and `REGION`
  blocks skipped, tags stripped (`<c>`, inline timestamps, `<v …>`), HTML entities decoded, white space collapsed.
  A track with inline timestamps is **rolling** (all automatic tracks, and broadcast manual ones like `CC1`).
- `TranscriptLines`: in a rolling track a cue's first line is dropped when it is not blank and equals the last line
  taken, and its other non-blank lines are new (held on 17,700 cues of 4 tracks); a plain track gives one line per
  cue, nothing removed.
- `TranscriptMarkdown`: the layout below.

**Markdown layout** (pinned by the approval snapshots in `tests/…Core.Tests/Transcripts/Snapshots/`):

```
# <title, or the video id>

- **Channel:** <channel>
- **URL:** <webpage_url>
- **Uploaded:** <yyyy-MM-dd>
- **Duration:** <mm:ss or h:mm:ss>
- **Captions:** manual, <language>   |   automatic (speech recognition), <language>

## Description

<the description as written; lines that Markdown would read as a heading or heading underline get a "\">

## <chapter title>        ← one per chapter, in order, empty ones too; without chapters one "## Transcript"

[mm:ss] <paragraph>

[h:mm:ss] <paragraph>     ← from one hour on
```

Missing fields (and an empty description) are left out. Labels are fixed English, whatever the UI language (user decision: the engine never writes UI-language text). A line goes to the last chapter that
starts at or before it (earlier lines to the first). A paragraph ends at a sentence end (`.`, `?`, `!`, `…`) after
350 characters, at any line after 700 (captions without punctuation), and before a `>>` speaker mark (the mark is
dropped). The timestamp is the start of the paragraph's first line, truncated to the second.

---

## 6. Engine API

Base: `http://127.0.0.1:<port>/api/v1`. JSON (camelCase, enums as camelCase strings, numbers never as strings).
Route constants live in `Contracts/ApiRoutes`. Every error response (401, 403, 404, 405, 500, …) has a
`{ code, args, message }` body (`EngineMessage`, codes in `Contracts/Api/ApiErrorCodes`, `api.*`). OpenAPI
document at `/openapi/v1.json` for non-.NET clients (no `servers` entry: the base URL comes from the discovery file).

### 6.1 Discovery and security

- **Discovery file** `data\engine.json` (readable only by the user):
  `{ "apiVersion": 1, "baseUrl": "http://127.0.0.1:47815", "token": "<random 256-bit>", "pid": 1234, "engineVersion": "1.0.0" }`.
  Written atomically once the server is listening and deleted on clean shutdown. Clients treat it as stale when
  the PID is gone or the health call fails. **This file is the integration contract for other programs.**
- Written to a temporary file that is created with a protected, user-only ACL (no inherited entries), then renamed
  over `engine.json`, so the token is never readable by anyone else and readers never see a partial file. On
  shutdown the engine deletes it only if it still holds its own token.
- **Port:** the `ApiPort` setting (default 47815), or the `Engine:Port` configuration override (`0` = dynamic);
  falls back to a dynamic port if that one is taken. The actual
  port is always in the discovery file.
- **Binds to `127.0.0.1` only.** Every endpoint needs `Authorization: Bearer <token>`. Requests whose `Host`
  is not `127.0.0.1:<port>`/`localhost:<port>` are rejected (DNS-rebinding defense). Requests with an `Origin`
  header are rejected; no CORS. Together these stop web pages from driving the engine. The checks run in that order
  (Origin, Host, token) on every route, the OpenAPI document included. Kestrel's configuration section and URL
  settings are ignored, so no setting can bind another address.
- The token is regenerated on each engine start: 256 random bits, base64url (43 characters).
- **Engine configuration** (command line `--Engine:<key>=…`, environment `Engine__<key>`, or `appsettings.json` next to
  the executable), all optional: `Port`, `DataRoot`, and `Tools:YtDlp`/`Tools:Ffmpeg`/`Tools:Deno` (tool path
  overrides, e.g. `YoutubeDownloadHelper.FakeYtDlp.exe` for UI development). User settings stay in the database.
- The engine process runs with `CultureInfo.InvariantCulture` (§7.5).

### 6.2 Endpoints (v1)

| Method & path | Purpose |
|---|---|
| `GET /info` | `{ apiVersion, engineVersion, tools: [{ tool, version, installed }], auth: { status, account }, blocks: [] }`. Also the health check |
| `POST /resolve` `{url, limit?}` | Metadata only: `{ kind: video\|playlist, id, title, channel, totalCount, truncated, entries[] }`. A YouTube video URL (even with `list=`) runs `-J --no-playlist`; anything else a flat listing (`--flat-playlist -J`, `limit` entries, default 1,000, at most 5,000), which prints a video's metadata for a video. Entries: kind (`video`, or `playlist` for the tabs of a channel URL without a tab — resolve them in turn), URL, YouTube video ID, title, duration, availability/live status where the listing has them, and `duplicate: queued\|downloaded` with the item ID (same rule as `POST /items`). A yt-dlp failure is `422` with its classified `error.*` message; missing tools `503` `resolve.toolsMissing`. Cookies: a per-run file like a job's (§5.7) |
| `POST /items` `{urls[] \| videoIds[], presetId?, folder?, paused?, expandPlaylists?: "none"\|"all", force?}` | Add; per-input result: added / duplicate / invalid / failed. Duplicate = listed twice, already queued (same URL or YouTube video ID), or in the archive; `force` adds anyway. YouTube video IDs are read from the URL up front. With `expandPlaylists: "all"` every other URL is resolved first: a playlist or channel tab becomes one result per video (with `playlist` = the input), a channel URL without a tab the videos of each tab; all or nothing per URL (`failed` with the yt-dlp error, `item.playlistEmpty`, `item.playlistTooLarge` past 5,000 items per request). The picker sends its selection as `videoIds` (or `urls` for non-YouTube entries) |
| `GET /items?state=&search=&cursor=&limit=` | List/snapshot: `{ items (queue order, with live progress), sequence, nextCursor }`. `sequence` is the event id the snapshot is consistent with (§6.3) |
| `GET /items/{id}` | Detail incl. transitions, attempts (runs, from the `item_events` rows) and the output tail |
| `POST /items/{id}/pause` · `/resume` · `/retry` | Item control. `204`; `404` `queue.itemNotFound`; `409` `queue.invalidTransition` |
| `POST /items/{id}/move` `{to: "top"\|"bottom"\|"before", beforeId?}` | Reorder |
| `DELETE /items/{id}?deleteFiles=` | Remove → `Removed`; also deletes the downloaded file (and its transcript) when `deleteFiles` |
| `POST /items/{id}/transcript` · `POST /items/transcript` `{ids[]}` | Fetch a transcript for `Completed` items (§5.8), again if they have one: `202`, or `204` when nothing was queued (an empty `ids`, or all already `Fetching`); `400` when `ids` is missing; `404` `queue.itemNotFound`, `409` `queue.invalidTransition` (the batch is all or nothing). `POST /items` and the watchers take an optional `transcript` (default: the `saveTranscript` setting) |
| `POST /queue/pause` · `/queue/resume` | Global control |
| `GET/POST /watchers` · `GET/PATCH/DELETE /watchers/{id}` · `POST /watchers/{id}/check` | Watchers (§5.5). `POST` takes `{ url, include?, presetId?, folderOverride?, intervalMinutes?, enabled?, backfill?, backfillCount? }` and answers `201` with the watcher; `422` with the yt-dlp error or `watcher.notChannelOrPlaylist`, `409` `watcher.alreadyWatched`, `503` `resolve.toolsMissing`. `PATCH` changes `include`, `presetId`, `folderOverride` (empty clears it), `intervalMinutes`, `enabled`, all or nothing. `DELETE` answers `204` (its items stay); `check` answers `202` (`watcher.checked` follows). Unknown ids are `404` `watcher.notFound` |
| `GET /auth` · `PUT /auth/cookies` · `DELETE /auth/cookies` · `POST /auth/verify` | Auth (status, import, log out, verify). `PUT` takes `{ cookies: [{ domain, path, name, value, secure, httpOnly, expires }] }` (the login window; a leading dot on the domain makes a domain cookie) or `{ netscape }` (a cookies.txt), exactly one; answers `{ auth, stored, skippedLines }`, `422` `auth.noYouTubeCookies` when nothing is on `youtube.com`. `DELETE` answers `204`. `verify` answers `{ auth, recovering }` (§5.7) |
| `POST /auth/refresh/begin` · `PUT /auth/refresh/complete` | Browser-refresh lease (§5.7). `begin` answers `{ leaseId, expiresAt, cookies }` (`409` `auth.notLoggedIn`, `auth.refresh.inProgress`): any token holder can read the jar, which is no new exposure, since same-user processes can already decrypt DPAPI data. `complete` takes `{ leaseId, cookies }` and answers `{ auth, stored }`; `409` `auth.refresh.noLease` / `auth.refresh.superseded`, `422` `auth.refresh.rejected` (not logged in) / `auth.refresh.unverified` (could not verify) / `auth.noYouTubeCookies` |
| `GET /settings` · `PATCH /settings` | Settings (stored in the DB). `PATCH` changes the fields present, all or nothing (`400` `api.invalidParameter`); `concurrency` is read-only |
| `GET /tools` · `POST /tools/check` · `POST /tools/{tool}/rollback` | Tools. `GET` answers `{ tools: [{ tool, version, installed, managed, channel, previousVersion, lastCheck }], ready, ytDlpChannel }`. `check` answers `202` and runs in the background (installs can outlast a request); `tools.changed` follows when it is done. `rollback` answers `204`; `404` `tool.unknown`; `409` `tool.notManaged` (a path override), `tool.rollback.noPreviousVersion` or `tool.rollback.previousVersionBroken`. Changing `ytDlpChannel` with `PATCH /settings` installs that channel's latest build in the background |
| `GET /diagnostics` | Diagnostics zip (`application/zip`, §10): `summary.json` (versions, OS, culture, login status without the account), `settings.json` (anonymized: the profile folder becomes `%USERPROFILE%`), `tools.json` (as `GET /tools`), `item-events.json` (the newest 500 `item_events`), `logs/` (engine logs, the end of a file past 8 MB) and `logs/jobs/` (the newest 20 job logs). Every entry is redacted like the logs and never holds cookies or the token |
| `GET /history?search=&cursor=&limit=` | Completed and skipped items, archive |
| `GET /events` | SSE stream (below) |
| `POST /engine/shutdown` | Graceful shutdown (`engine.stopping` to every stream, then running jobs go back to `Queued` with their partial files kept; every change is already committed) |

Bad query or body values answer `400` `api.invalidParameter` (arg `parameter`). Cursors are opaque strings.

### 6.3 Events (SSE)

Every event has a monotonically increasing `id`: the internal event bus's sequence number (events the API does not
show leave gaps). On reconnect, the client sends `Last-Event-ID` (header, or the `lastEventId` query parameter).
The engine replays from a ring buffer (2,000 events) when every later event is still in it, and otherwise sends
`resync` (`{ sequence }`), after which the client refetches its snapshots. A stream opened without `Last-Event-ID`
starts with `resync`. A client normally fetches `GET /items`, connects with `Last-Event-ID: <sequence>`, and ignores
events whose id is not above its snapshot's `sequence`. Sequence numbers start over when the engine restarts, so a
client that reconnects to a new engine (a new token or PID in the discovery file) always refetches. An idle stream
gets a comment line every 15 s; a client that falls 4,096 events behind is disconnected (it reconnects and gets the
replay or `resync`). Contracts: `Events/EventTypes` names every event and its data record.

The .NET client's store (`YoutubeDownloadHelper.Client`) takes the equivalent route that needs no special first
step: it opens the stream without `Last-Event-ID`, and on every `resync` fetches `GET /items` (all pages, keeping the
first page's `sequence`) and then `GET /info` and `GET /watchers`, applying only later events. It reconnects with backoff (250 ms
doubling to 10 s), treats 45 s without a line (three missed heartbeats) as a dead connection, and refetches when an
event names an item it does not have (e.g. a `queue.reordered` after an item was missed between snapshot pages).

`item.added` · `item.updated` (state/metadata) · `item.progress` (throttled: phase, bytes, total, speed, eta,
fraction) · `item.removed` · `queue.reordered` · `queue.blocked`/`queue.unblocked` (`{ block, reason }`, also for
`pausedByUser`) · `watcher.updated` · `watcher.removed` · `watcher.checked` · `auth.changed` · `auth.refreshRequested` · `tools.changed`
(an install or rollback finished, an update check finished, or the tools' health changed: every tool's status) · `tools.install` (install progress, or its
failure) · `notify` (user-facing: completed, failed, login needed, watcher found N new) · `engine.stopping` ·
`resync`.

`notify` events are what the UI turns into toasts, so a future UI gets the same notifications for free. The stream
derives them from other events and publishes them on the bus, so each has an id of its own (`notify.item.completed`,
`notify.item.failed`, `notify.auth.loginNeeded` when the status becomes `Expired`, `notify.watcher.newItems` when a
watcher's poll queued videos).

**The API is language-neutral.** User-facing information travels as `{ code, args, message }`: `code` is a stable
identifier (e.g. `error.unavailable.private`, `notify.watcher.newItems`), `args` are its parameters, and
`message` is an English fallback for third-party clients. Clients localize from `code` + `args`. Raw yt-dlp
output is passed through untranslated (Details/Log only).

---

## 7. WPF application

### 7.1 Main window (qBittorrent-style)

```
┌ Toolbar: [+ Add] [▶ Resume] [⏸ Pause] [✖ Remove] [⤒ Top] [⤓ Bottom] │ [⚙ Settings]      🔍 search ┐
├ Sidebar ─────────┬ Queue table (DataGrid, virtualized) ──────────────────────────────────────────────┤
│ STATUS           │ # │ Title │ Channel │ Status │ Progress ▓▓▓░ │ Size │ Speed │ ETA │ Preset │ Added   │
│  All (42)        │ … sortable, column chooser, widths persisted, drag-to-reorder, multi-select       │
│  Downloading (2) │                                                                                    │
│  Queued (5)      ├ Details pane (tabs): General │ Attempts & errors │ Log ─────────────────────────────┤
│  Paused · Waiting│  URL, file path, preset, availability badge (Members / Premium), timestamps…        │
│  Completed · Fail│                                                                                    │
│ WATCHERS         │                                                                                    │
│  Channel A (3 new│                                                                                    │
├──────────────────┴────────────────────────────────────────────────────────────────────────────────────┤
│ Status bar: ● Engine connected │ 👤 Logged in (or ⚠ Login expired — Log in) │ ↓ 12.3 MB/s │ yt-dlp 2026.10.x │
└───────────────────────────────────────────────────────────────────────────────────────────────────────┘
```

- WATCHERS: one entry per watcher (channel name or playlist title) with its item count; selecting it shows the items
  it queued. "N new" counts the items it queued after the newest one the user has seen in its entry (kept in
  `app.json`), so opening the entry clears it. A "Manage watchers…" link under the list (and the toolbar's Watchers)
  opens the Watchers window (§7.2).
- Row context menu: Open file, Open folder, Copy URL, Pause/Resume, Retry, Move to top/bottom, Remove,
  Remove and delete files.
- Queue blocks show as a dismissible banner ("Waiting for network…", "Disk full — free up space or change
  the download folder").

### 7.2 Dialogs and windows

- **Add:** multiline URL box (prefilled from the clipboard if it holds a supported URL), preset dropdown,
  destination (default: per-channel), "Add paused". Calls `/resolve`. Playlists/channels open the **picker**:
  checklist with title, duration, members/premium badge, "already downloaded" marker, select all/none; a channel
  URL without a tab first offers its tabs. The selection is added as `videoIds`.
- **Watchers:** list plus Add/Edit (URL → resolved channel name; checkboxes Videos / Shorts / Past streams /
  Members-only; preset; folder; "Also download the latest N existing videos"); Check now; enable/disable.
- **Settings:**
  - General: download folder, start with Windows, close button minimizes to tray, keep downloading after Exit.
  - Downloads: default preset, filename preview.
  - Account: status, Log in / Log out, Import cookies.txt.
  - Updates: app version + Check now (and Restart to update when one is found); tool versions + Check for tool
    updates (`POST /tools/check`); yt-dlp channel (stable/nightly, saved with OK/Apply, with "only if downloads are
    broken and a fix hasn't reached Stable yet"); Roll back yt-dlp (asks first; `POST /tools/yt-dlp/rollback`).
  - Advanced: API port, copy API token, open data folder, open logs, **Export diagnostics** (zip of logs
    with cookies/token redacted, for helping friends remotely).
- **First-run wizard:** Language (§7.5) → Welcome → download folder → install tools (progress) → YouTube login (optional;
  explains why it's needed for members-only and Premium) → start with Windows (on by default) → done.
  - Each page applies its choice on Next (the folder with `PATCH /settings`, start with Windows through `IAutostart`);
    Skip, on the optional pages (folder, login, start with Windows), moves on without it. The language switches as soon
    as it is picked. The tools page shows the engine's own first-start installs live (`tool.install`,
    `tools.changed`) and never blocks Next: installs go on in the background; Try again is `POST /tools/check`.
  - Shown instead of the main window while `app.json` has no `firstRunCompleted`; Finish, and closing the wizard any
    other way, set it (everything is also in Settings). A `--minimized` or toast launch does not show it; the first
    window shown later (tray Open, a second launch) is the wizard.
  - Layout (#105): a Windows 7 wizard. A white header band (the page's bold title, a one-line subtitle and the app icon
    on the right, a divider below), the page in the common dialog frame's content area, and its footer with the step
    counter on the left and Back / Skip (optional pages) / Next (Finish on the last page) / Cancel. Cancel closes the
    wizard (so it counts as done). The tools page has a row per tool: a check or error icon, its name, its status text
    ("Downloading… 40%", no spinner) and the theme's progress bar while it installs. A page's note or error is a tinted
    band with its icon.
- **Login window** (§5.7): the common dialog frame around the hint and the WebView2 (the page itself is Google's);
  the footer has an "Import cookies.txt…" link on the left (it picks the file, closes the window and imports it, as
  Settings → Account does) and Cancel.

### 7.3 Tray and notifications

- Closing the window minimizes to the tray (configurable: the `closeToTray` setting, on by default; the app keeps a
  copy in `app.json` so it can decide before the engine answers). Tray menu: Open, Pause all / Resume all, Add from
  clipboard, Exit. The icon is WinForms' `NotifyIcon`; its menu is a WPF `ContextMenu` (Aero, with the `Icon*` icons
  like the queue's menu), opened on a right click and made the foreground window so a click elsewhere closes it.
- Toast library: `Microsoft.Toolkit.Uwp.Notifications` (`ToastContentBuilder`, `ToastNotificationManagerCompat`).
  It works unpackaged under Velopack and needs a Windows TFM for `YoutubeDownloadHelper.App` (`net10.0-windows10.0.19041.0`). It
  registers the Velopack AUMID with the display name "Youtube İndirgeç" and a COM activator on `current\YoutubeDownloadHelper.exe`
  (spike: `docs/spikes/velopack.md`).
- Toasts come from `notify` events: download finished (click → open folder), failed, login expired (click →
  login), watcher found new videos, app update available. A click on a toast while the app is not running starts it
  with `-ToastActivated`: it starts in the tray, and the click's action decides what shows.

### 7.4 Engine supervision (in YoutubeDownloadHelper.exe)

- The engine supervisor is the store's `IEngineLocator` (§4.2): the store asks it before every (re)connect.
- At startup: read the discovery file → `GET /info`. If it fails, start `YoutubeDownloadHelper.Engine.exe` (hidden, from the install
  folder, not tied to the app's process) and wait up to 15 s for it to be ready. An attempt ends early when the engine
  exits with a failure code; an engine that exits with `AlreadyRunning` (3) is not a failure, since the other engine
  may still be starting. A missing executable, or a running engine of another API version, fails at once.
- Connection lost: "Reconnecting…" banner; restart the engine with backoff (3 attempts in all, 2 s then 4 s apart; the
  banner shows the attempt), then an error panel with **Open logs** / **Export diagnostics** and **Try again**. The attempts count afresh after a connection that lasted 1 minute, so an engine that dies
  right after every start ends at the error panel instead of restarting forever. The app's store reconnects with a
  backoff of 250 ms up to 2 s (the engine is local).
- **Exit:** `POST /engine/shutdown`, then quit. With "keep downloading after Exit" on (read with `GET /settings` at
  Exit), only the UI quits. No engine is started once Exit begins. Closing the main window hides it in the tray, or is
  Exit when close-to-tray is off.
- If the UI crashes, the engine keeps running and the next UI launch reconnects. When "keep downloading after
  Exit" is off, the engine exits on its own after **10 minutes with no connected client and an idle queue**. A
  connected client is an open `GET /events` stream. The queue is idle when no item is running or waiting for a
  retry, and no item is queued (unless the user paused the queue); the engine checks every 30 s.
- App single instance: a second `YoutubeDownloadHelper.exe` launch activates the existing window and exits. A named
  mutex and a named event, session-local and user-only, per data folder; the second launch sets the event (after
  `AllowSetForegroundWindow`) and the first brings its window to the front. `--minimized` starts in the tray, without the window.
- **UI development:** `--data-root <folder>` (discovery file, logs and `app.json` there; a started engine gets
  `--Engine:DataRoot`), `--engine <exe>` and `--fake-tools <FakeYtDlp.exe>` (a started engine gets the three tool
  overrides). `scripts/Start-DevApp.ps1` builds and runs the app that way, on an engine with FakeYtDlp.
- Background duties while running: the 24 h browser cookie refresh and answering `auth.refreshRequested` (§5.7).

### 7.5 Localization (Turkish default, English)

- **Languages:** Turkish (`tr-TR`, default on first run regardless of the Windows language) and English
  (`en-US`). Picked in the first-run wizard's first page and in Settings → General. It switches at runtime with
  no restart.
- **Mechanism:** `.resx` resources (`Strings.resx` = Turkish as the neutral/default culture,
  `Strings.en.resx`) with generated strongly typed accessors. XAML binds through a small `Loc` markup extension
  backed by a localization service that raises change notifications, so a language switch updates the open
  windows live. UI keys are `Area_Name` with `{0}` placeholders (code refers to them with `nameof(Strings.Key)`).
- **Engine messages:** a resource named after the code (`error.auth.membersOnly`) with the args as named placeholders
  (`{title}`). With no such resource, or an arg it needs missing, the app shows the engine's English `message`.
- **Which language:** the engine's `uiLanguage` setting is the source of truth and applies once connected. The app
  keeps the last language in `app.json` (§8) so it shows it before the engine answers (and when none does). A switch
  in the app applies at once and is patched into the engine's settings (on the next connection when there is none).
- **Everything user-facing is localized:** UI text, friendly error messages (by engine `code`), toasts, tray
  menu, wizard, and the plain-language parts of the diagnostics. Not localized: raw yt-dlp output, logs, the API.
- **Formatting:** dates, sizes ("1,5 GB" vs "1.5 GB"), speeds, and ETAs use the selected UI culture.
- **The Turkish-I rule (critical):** under `tr-TR`, `"file".ToUpper()` gives `"FİLE"` and `"FILE".ToLower()`
  gives `"fıle"`, which silently breaks comparisons. Rules: all non-display string operations (URL/host checks,
  file extensions, classifier patterns, cookie names, config keys) use `Ordinal`/`OrdinalIgnoreCase` or the
  invariant culture. Analyzers CA1304/CA1305/CA1307/CA1309/CA1310/CA1311 are set to *error*. `YoutubeDownloadHelper.Engine.exe` runs
  with `CultureInfo.InvariantCulture`. The UI culture is applied only to display.
- **Tests:** resource parity (every key exists in both languages, with matching format placeholders, and every
  message code constant in Contracts has a translation), and the Core, Engine, Client and App test suites run under
  `tr-TR` (xUnit v3 `--culture`) as well as the default culture to
  catch Turkish-I bugs. A canary test proves the culture switch took effect.
- **Paths:** the default download folder `%USERPROFILE%\Downloads\Youtube İndirgeç` contains non-ASCII
  characters on purpose, so Unicode-path problems (yt-dlp, ffmpeg, Deno) surface early. M0 spike: works with
  non-ASCII tools, work and destination folders, given `--encoding utf-8` (`docs/spikes/progress-and-paths.md`).

### 7.6 Visual style

A classic, information-dense "Windows 7 era" look, **light only** (no dark mode, the app does not follow the system
theme). WPF's Aero theme (`PresentationFramework.Aero`, `aero.normalcolor.xaml`) is the base control theme; the app's
own dictionaries in `App/Resources/Theme/` sit on top of it, merged in this order by `App.xaml`:

- `Colors.xaml`: the palette below as semantic brushes (`TextSecondaryBrush`, `ErrorTextBrush`, `SelectionBrush`,
  `StatusDownloadingBrush`, …).
- `Typography.xaml`: Segoe UI 12px (`AppWindow`, the style every window sets), the font size keys and the shared text
  styles (`Body`, `Caption`, `Value`, `Secondary`, `Hint`, `Label`, `Strong`, `PageHeader`,
  `ErrorText`, `GroupLabel`, `BadgeText`, `NumberCell`, …).
- `Icons.xaml`: 16×16 vector icons (`Icon*` geometries, 1.5px stroke) drawn with the `Icon`/`SmallIcon` path styles.
- `Controls.xaml`: base control styles (`Button`, `TextBox`, `ComboBox`, `ToolBarButtonStyle`, `IconButtonStyle`,
  `AccentButtonStyle`), the toolbar band and its buttons (main window and Watchers window) and the `Table` (`DataGrid`)
  shared by the queue and the dialogs.
- `Controls.Main.xaml`: the main window's styles (search box, sidebar, queue cells, progress
  cell, details pane, status bar, banners). The progress fill follows the row's state: green while it runs or waits in
  the queue, yellow when paused, waiting or failed part way, blue when done.
- `Controls.Dialogs.xaml`: the dialogs' styles: the common frame (`DialogContent` white area with 12px margins,
  `DialogFooter` `#F0F0F0` band with a top divider, `DialogButtons` bottom-right with `DialogPrimaryButton` (default +
  accent) then `DialogButton` (Cancel)), section headings and group boxes, error/warning messages with their icon, link
  buttons, tinted pills, `DialogTable` (the `Table` in a 1px frame, read-only), the Settings page list (the sidebar's
  look, `DialogPageList`) and the Watchers table's status texts, the tinted message band (`DialogMessageBand`) and the
  wizard's header band and tool rows (`Wizard*`). Every dialog (Add, picker, Settings, Watchers, watcher editor, the
  first-run wizard and the login window) uses the common frame; `ThemeTests` checks it.

**Views use theme keys only:** no literal colours, font sizes or icon fonts in a view, and no private copies of the
shared text styles (a view may still set a margin). A new colour or style goes into the theme first. App tests check
this (`ThemeTests`): no Fluent resource keys or `ThemeMode`, every window resolves its resources, no literal colours or
font sizes in views, and none in the views' code either (`Colors.*`, `Brushes.*`, `new SolidColorBrush`, fonts; code
looks theme keys up with `TryFindResource` / `SetResourceReference`).

| Use | Value |
|---|---|
| Font | Segoe UI 12px; small 11px, tiny 10px, page header 15px semibold |
| Window / chrome background | `#F0F0F0` |
| Content background (lists, panes) | `#FFFFFF` |
| Text / secondary text | `#1E1E1E` / `#6D6D6D` |
| Column header text / group label | `#4C607A` / `#4A5A70` (group label 11px semibold, upper case) |
| Toolbar band | gradient `#FDFDFD`→`#EEF1F5`, bottom border `#C5C9CF`; button 26px high, radius 3, hover border `#A9C8E8`, hover fill `#F2F8FE`→`#DCEBFB` |
| Sidebar | background `#F6F8FB`, right border `#D5DBE3`, item 22px |
| Selection (rows, sidebar) | fill `#CCE8FF`, border `#99D1FF` |
| Table | header 24px, row 21px, alternate row `#F7F9FC`, header divider `#D5D5D5`, column divider `#E5E5E5`, numbers tabular + right aligned |
| Progress bar | 14px, track `#E6E6E6`, border `#B2B2B2`; fills downloading `#5FD35F`→`#2FA82F`, paused `#F2D35A`→`#D6AD1A`, completed `#7FB4EC`→`#3F84D4`; percentage centred, 10px |
| Status text | error `#C42B1C`, waiting `#9D5D00`, success `#1E7B1E` |
| Status dots (sidebar) | all/queued `#8A8A8A`, downloading `#2FA82F`, paused `#D6AD1A`, waiting `#E08A00`, completed `#3F84D4`, failed `#C42B1C` |
| Accent (badges, links) | `#2A7FD4` (links `#0066CC`) |
| Primary button | gradient `#2677C9`→`#1D69B6`, border `#1A5EA3`, white text |
| Controls | button min 75×23, text box / combo box min height 23 |
| Status bar | 24px, `#F0F0F0`, top border `#D5D5D5`, cells separated by `#D5D5D5` |

All text colours pass 4.5:1 on their background; keep it that way when a value changes. Two values differ from the
design canvas for that reason: success **text** is `#1E7B1E` (the canvas's `#2FA82F` is 3.1:1 on white; it stays for
fills, dots and progress), and the primary button is the darker `#2677C9`→`#1D69B6` gradient instead of flat `#2A7FD4`
(white on `#2A7FD4` is 4.1:1). For the same reason the sidebar's "N new" pill is `#1F6FBF` (white 10px text, 5.1:1).

---

## 8. Data storage

Per-Windows-user data folder `%LOCALAPPDATA%\YoutubeDownloadHelperData\`. It must stay **outside** Velopack's
install root `%LOCALAPPDATA%\YoutubeDownloadHelper\`: Velopack's uninstall deletes the whole root, and its
updater kills every process running from it (M0 spike, `docs/spikes/velopack.md`). Kept separate, the data
survives updates, uninstall and reinstall:

```
state.db            SQLite, WAL mode, EF Core migrations (run by the engine at startup, after a DB backup)
backups\            state-<utc>-before-<migration>.db, taken only when a migration is pending (last 5 kept)
engine.json         discovery file (user-only ACL)
auth\cookies.bin    DPAPI-encrypted cookie jar generations
webview-profile\    WebView2 login profile (owned by YoutubeDownloadHelper.exe)
tools\<tool>\<ver>\ managed binaries (installs are staged in tools\.staging\)
work\<itemId>\      partial downloads, per-job cookies file (a resolve outside a job: work\resolve-<guid>\)
cache\yt-dlp\       yt-dlp's private --cache-dir
logs\               engine-*.log, app-*.log (rolling, 14 days), jobs\<itemId>-<attempt>.log
app.json            the app's last UI language (§7.5; the engine's settings are the source of truth), the queue
                    table's columns, per watcher the newest item seen in its sidebar entry (§7.1), and when the
                    last browser cookie refresh ran (§5.7), and whether the first-run wizard ran (§7.2)
```

Every table has an integer `id` (SQLite `AUTOINCREMENT`, so ids are never reused), `created_at` and `updated_at`;
EF Core stamps the timestamps on save. Natural keys (`settings.key`, `tools.tool`, `schema_info.key`) are unique
indexes.

Tables: `items` (url, extractor, video_id, title, channel, upload_date, availability, preset_id, folder,
state, position, attempt, next_attempt_at, error_category, error_message, file_path, size, removed_at,
watcher_id?, account_id, transcript, transcript_state, transcript_path, transcript_attempt,
transcript_queued_at, transcript_wait, transcript_next_attempt_at, transcript_error_category/code/args/message
(§5.8)) · `item_events` (transitions; the event that
ends a yt-dlp run also has its exit code and last 200 output lines) · `watchers` (… transcript) · `settings` (key →
JSON) · `tools` (tool, current,
previous, channel, last_check) · `schema_info`. The download archive is a query over `items` (§5.4), not a
table; history is `Completed` and `Skipped` items, newest `updated_at` first. Items are never hard-deleted:
removing one sets `state = Removed` and `removed_at`, clears `file_path`, and writes an `item_events` row.

Names are snake_case. Enums are stored by name (reordering an enum never touches data). Timestamps are UTC Unix
milliseconds, so SQLite can compare and sort them; EF Core cannot order `DateTimeOffset` stored as text.
Settings the user never changed are not stored, so they follow the current default.

---

## 9. Distribution and updates

- **Packaging:** Velopack. A single package contains `YoutubeDownloadHelper.exe`, `YoutubeDownloadHelper.Engine.exe`, and dependencies, both published
  self-contained for win-x64 into one folder (`vpk pack --mainExe YoutubeDownloadHelper.exe`). `Setup.exe` installs per user (no
  admin) to `%LOCALAPPDATA%\YoutubeDownloadHelper\` (Velopack's install root: `current\`, `packages\`,
  `Update.exe`). Pack ID `YoutubeDownloadHelper`, pack title / shortcut name "Youtube İndirgeç". The M0 spike
  confirmed the non-ASCII title in shortcuts, Add/Remove Programs and toasts (`docs/spikes/velopack.md`).
  Shortcuts point to `current\YoutubeDownloadHelper.exe` and carry the AUMID `velopack.YoutubeDownloadHelper`, which
  `VelopackApp.Run()` also sets on the process.
- **App icon:** a red rounded square with a white download arrow. The vector source is
  `App/Resources/AppIcon.xaml` (`AppIconDrawing` on a 16-unit grid, whole-unit coordinates; the app merges it, and
  `AppIconImage` is there for in-app use such as the wizard header). `scripts/New-AppIcon.ps1` renders it with WPF to
  `App/Resources/AppIcon.ico` (16, 20, 24, 32, 40, 48, 64 px as 32-bit DIBs, pixel-snapped about the centre; 256 px
  PNG) and, with `-PreviewPath`, a light/dark preview (`docs/screenshots/105/icon.png`); both files are committed and
  the script is rerun after a change to the source. Used by: `ApplicationIcon` of both exes (the engine links the
  app's file), every window (no `Icon` is set, so WPF shows the exe's icon at the exact system sizes), the tray icon
  (the .ico embedded in the app, at the system small-icon size, so 16/20/24/32 px by DPI; the red tile reads on light
  and dark taskbars, so no light variant), toasts (the toolkit's AUMID registration takes the exe's icon; installed,
  the Velopack shortcut carrying the AUMID shows the same icon) and `vpk pack --icon` (Setup.exe, Add/Remove
  Programs). App and Engine tests read the icon group from the built exes.
- **Merging the two publishes** (`scripts/Build-Release.ps1`): files both publish can differ. The app gets some
  assemblies from NuGet packages and the Windows Desktop runtime (the real `WindowsBase`, `System.Drawing`, …), the
  engine the same names from the ASP.NET framework or as base-runtime facades. The higher file version wins, and the
  app's file on a tie; any other difference fails the build. `Microsoft.Extensions.Logging` is pinned to the runtime
  patch so both sides carry the same version.
- **vpk and the non-ASCII title:** vpk 1.2.161 cannot build delta packages when the title is non-ASCII
  (velopack#1105, fixed upstream but only in a prerelease so far). Until a stable vpk includes the fix, pack with
  `--delta none` (full ~100 MB download per update). Keep the `Velopack` library and `vpk` (a local dotnet tool) on
  the same pinned version.
- **Release pipeline (GitHub Actions):** PR → build + test. Tag `v*` (`.github/workflows/release.yml`) → build +
  test → `scripts/Build-Release.ps1` (publish + `vpk pack`) → `vpk upload github` as a **draft** release (a
  pre-release for a SemVer suffix). The draft is checked and published by hand; installed apps only see published
  releases (public repo, Releases as the update feed). Running the workflow by hand is a dry run: the packages are a
  workflow artifact and nothing is uploaded.
- **No update at startup:** `VelopackApp` runs with `SetAutoApplyOnStartup(false)`, so a downloaded update is never
  applied when the app starts (an engine left running would be hard-killed); only the flow below applies one.
- **App updates:** the UI checks at startup and every 6 h. If an update is available, a banner/toast offers
  "Restart to update". On accept: download → `POST /engine/shutdown` → **wait for the engine process to exit** →
  `ApplyUpdatesAndRestart`. The graceful stop is required: before swapping `current\`, Velopack's `Update.exe`
  hard-kills every process whose image is under the install root (no shutdown code runs). That kill is only a
  safety net. The restarted app starts the new `YoutubeDownloadHelper.Engine.exe` as usual (§7.4).
  - The app (`UpdateService` behind `IAppUpdater`, a `GithubSource` on the repository's published releases) uses
    `WaitExitThenApplyUpdates(restart: true)` and then its normal Exit path, so the tray icon goes and the logs are
    flushed before `Update.exe` applies the update. The engine is shut down whatever "keep downloading after Exit"
    says, and the supervisor starts no other one; the app waits up to 30 s for the engine's process to exit.
  - A failed download leaves the engine alone; a failed apply starts the engine again. Both show on the banner and
    can be retried. One toast per new version. A build not installed by Velopack (development) never checks.
  - The banner's button and a click on the toast are the accept; Settings → Updates (#63) shows the app version and
    calls Check now on the same service.
- **WebView2 runtime:** present on Windows 11 and on most Windows 10 machines. The wizard's login page detects it
  (IWebView2Runtime); when it is missing, Log in first downloads and runs Microsoft's Evergreen bootstrapper
  (MicrosoftEdgeWebview2Setup.exe /silent /install, per user without admin rights), then opens the login window.
  A failed install says so and points to the cookies.txt import; the page can be skipped.
- **Autostart:** `HKCU\…\Run` → `…\current\YoutubeDownloadHelper.exe --minimized` (stable across updates).
- **Uninstall:** Velopack deletes the whole install root. The `OnBeforeUninstallFastCallback` hook (killed after
  30 s, no UI; uninstall may be silent) removes the Run key and calls `ToastNotificationManagerCompat.Uninstall()`.
  The data folder (§8) is outside the install root and is **kept**, so a reinstall picks it up.
- **Code signing:** none in v1. The friends get a short "More info → Run anyway" note for SmartScreen. Azure
  Trusted Signing is an option later.

---

## 10. Logging and diagnostics

- Serilog, structured, rolling files for both processes; correlation by item ID and attempt. The engine writes
  `logs\engine-<yyyyMMdd>.log` (daily, also rolled at 1 GB), deletes files older than 14 days, and formats with
  the invariant culture. The app writes `logs\app-<yyyyMMdd>.log` the same way.
- Cookie values, the API token, and the `Authorization` header are **always redacted**. In the engine an enricher
  rewrites every property of every event before any sink sees it: the token wherever it appears;
  `Authorization`/`Cookie`/`Set-Cookie` header values; `Bearer`/`Basic` credentials; the value column of Netscape
  cookie lines; and the whole value of a property named like a secret (`Authorization`, `Cookie(s)`, `Token`, …).
  Message templates are constant text and are not rewritten, so secrets must always go in properties.
- **Export diagnostics** collects logs, the anonymized settings, tool versions, and recent `item_events`. The app
  saves one zip: the engine's `GET /diagnostics` under `engine/`, and under `app/` its own logs and a summary (app
  version, OS, update state, whether the engine answered). The app redacts its entries the same way (the patterns are
  shared in `YoutubeDownloadHelper.Contracts.Diagnostics.SecretRedactor`). Without an engine the zip has the app's part
  and the reason.

## 11. Testing strategy

- **Unit:** state machine transitions (table-driven), error classifier against captured stderr fixtures, retry
  scheduling with a fake clock, preset → argument snapshots, watcher diffing, progress parsing, cookie merge
  guards and the recovery ladder, resource parity. Core, Engine, Client and App tests also run under `tr-TR`.
- **Integration:** the real engine via `TestServer` with `YoutubeDownloadHelper.FakeYtDlp` scenarios: progress, pause/resume,
  crash recovery (kill mid-download, restart, resumes), auth → WaitingAuth → re-login, 429 backoff, tool broken →
  update → requeue, disk full block, SSE reconnect/resync.
- **Contract:** OpenAPI snapshot test, so API changes are deliberate.
- **Architecture:** dependency rules (see 4.1).
- **Manual release checklist (real YouTube):** public video, members-only video, Premium format, playlist
  picker, watcher with members tab, sleep/resume mid-download, network unplugged, update with downloads running.

---

## 12. Milestones

| # | Milestone | Done when |
|---|---|---|
| **M0** | **Spikes** (de-risk before building) | (a) Google sign-in works in WebView2 and the exported cookies download a members-only video; (b) progress-template JSON parsing; (c) cookies + Deno are enough without a PO-token plugin; (d) a Velopack package with two executables updates cleanly while the engine is running, with a non-ASCII title; (e) cookies **injected** into a fresh WebView2 profile keep the session logged in (needed for browser refresh), and yt-dlp writes rotated cookies back; (f) yt-dlp + ffmpeg + Deno work with a non-ASCII download path |
| M1 | Engine core | Solution skeleton, persistence, queue actor + state machine, runner, classifier/retry, archive, tool install, API + SSE + OpenAPI. **Usable headless via curl.** |
| M2 | WPF client | Client library, localization infrastructure (tr/en, from the first window), main window, Add dialog + playlist picker, details pane, tray, toasts, engine supervision |
| M3 | Auth | Login window, cookies.txt import, verification, versioned jar + writeback merge, keep-alive ping, browser refresh lease, recovery ladder, WaitingAuth flow, expiry toasts |
| M4 | Watchers | Model, polling, members tab, diffing/backfill, UI |
| M5 | Updates & distribution | Tool auto-update + rollback, Velopack app updates, first-run wizard, CI release pipeline, diagnostics export |
| M6 | Hardening & friend beta | Soak test (long queue, sleep/resume, network loss), wording pass on all errors, beta with friends |
| v2 | Later | Livestreams, subtitles, SponsorBlock, speed limits/schedule, concurrency UI, `ydh` CLI, browser extension, LAN access, clipboard monitoring, drag & drop, multiple accounts |

## 13. Risks

| Risk | Likelihood / impact | Mitigation |
|---|---|---|
| Google blocks sign-in in embedded WebView2 ("browser may not be secure") | Low / High (M0 spike: sign-in works with the default user agent, `docs/spikes/webview2-login.md`) | Fallbacks if Google starts blocking it: cookies.txt import (always available); optional `--cookies-from-browser firefox` import. |
| YouTube changes break yt-dlp | High / Medium | Auto-update, forced update on extractor errors, nightly channel, rollback |
| Bot checks / PO-token requirements tighten | Medium / High | Cookies + Deno by default; tool manager can add the plugin; classifier routes these errors to Auth/ToolBroken |
| Account flagged for automated downloading | Low / High | Concurrency 2, start jitter, watcher interval ≥30 min, staggered polls |
| Cookies invalidated by rotation | Medium / Medium | Single engine-owned cookie lineage; three-way writeback merge; keep-alive pings; browser refresh; one-step rollback; one-click re-login as the last resort |
| A second rotator moves the session two steps past the engine's jar (M0 spike: Google accepts only the current and previous `*PSIDTS`; yt-dlp never rotates) | Medium / High | Browser refresh starts from the engine's current jar under a lease; the WebView2 profile's cookies are deleted after every login/refresh, so nothing else holds a live copy; only verified results are kept |
| Turkish-I / culture bugs | Medium / Medium | Ordinal/invariant rules enforced by analyzers; Core/Engine/Client/App tests under `tr-TR`; engine runs invariant |
| Antivirus quarantines yt-dlp.exe (PyInstaller build) | Medium / Medium | Health check → `ToolsMissing` → reinstall; a note for the friends |
| Long or Unicode paths, odd titles | Medium / Low | yt-dlp Windows filename sanitizing + title trimming; tests with real titles |
| Local malware calls the API | Low / Medium | Token, user-only ACLs; same-user malware is out of scope (it could read browser cookies anyway) |

## 14. Open questions

None blocking. To be tuned during beta: keep-alive ping and browser-refresh intervals (6 h / 24 h starting values).
How long an unused jar stays valid over days is measured in the soak test (#65; questions in
`docs/spikes/cookie-refresh.md`, "Multi-day check").

Resolved 2026-10-27: app name, yt-dlp channel, "Best" preset, session longevity, live URL handling, UI language.
See the decisions log (§3).
