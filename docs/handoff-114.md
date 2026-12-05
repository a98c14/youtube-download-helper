# Handoff: issue #114 (transcripts)

Work in progress on `feature/transcripts`, in three parts. The last part deletes this file. Read
`docs/PLAN.md` §5.8 (the design, including the parts not built yet) and `docs/spikes/transcripts.md` first.

## Part 1 (done): spike + Core `Transcripts/`

- Spike: `docs/spikes/transcripts.md`. Decisions merged into PLAN.md: §5.8 (new), §2 (transcripts no longer a
  non-goal; player subtitles still are), §3 (decisions log row), §6.2 (transcript routes, `transcript` option),
  §8 (columns).
- Core, pure, no DI registration yet (`src/YoutubeDownloadHelper.Core/Transcripts/`):

| Type | What |
|---|---|
| `CaptionListing` | `Parse(JsonElement)` → `Language`, `OriginalAudioLanguage`, `Manual` and `Automatic` keys (only tracks with a `vtt` format). |
| `TranscriptInfo` | `Parse(string \| JsonElement)` → `ResolvedVideo Video` (reuses the Runner's parser), `Url` (`webpage_url`), `Description`, `Chapters` (`VideoChapter(Start, Title)`), `Captions`. Null when not a single video. |
| `CaptionSelector` | `Select(CaptionListing)` → `CaptionTrack?` (null = `NotAvailable`); `LanguageOf(key)`; `OriginalSuffix`. |
| `CaptionTrack(Key, Kind, Language)` | `CaptionKind Manual \| Automatic`; `SubLangsPattern` (regex-escaped key for `--sub-langs`); `WriteOption` (`--write-subs` / `--write-auto-subs`). |
| `VttParser` | `Parse(string)` → `VttDocument(Cues, IsRolling)`; `VttCue(Start, End, Lines)`; `Clean(line)`. |
| `TranscriptLines` | `From(VttDocument)` → `TranscriptLine(Start, Text)` list, rolling duplicates removed. |
| `TranscriptMarkdown` | `Write(TranscriptInfo, CaptionTrack, lines)` → the `.md` text (`\n`, one trailing newline); `FormatTime`. |
| `TranscriptFiles` | `PathFor(videoPath)` → `<dir>\<name>.transcript.md`; `CaptionPath(workDir, key)` → `<work>\captions.<key>.vtt`; `Encoding` (UTF-8, no BOM). |
| `YtDlpTemplates.CaptionOutput` | `captions.%(ext)s` (for `-o subtitle:`). |

- Tests: `tests/YoutubeDownloadHelper.Core.Tests/Transcripts/` (fixtures in `Fixtures/`, approval snapshots in
  `Snapshots/`). Whole Core suite: 721 passed, also under `tr-TR`.

## Part 2: engine path, job kind, persistence, API, FakeYtDlp

What the spike settled for the command builder (exact strings):

- Download with a transcript: append to `Download(...)`:
  `-i`, `track.WriteOption`, `--sub-langs`, `track.SubLangsPattern`, `--sub-format`, `vtt`,
  `-P`, `subtitle:` + `paths.WorkDirFor(itemId)`, `-o`, `subtitle:` + `YtDlpTemplates.CaptionOutput`.
  Only when a track was selected; no track → no caption options, transcript `NotAvailable`.
  `-i` is required: without it a caption error (429) aborts the whole video. With it real errors still print
  `ERROR:` and exit 1 (verified for "video unavailable" and "Requested format is not available").
- Transcript job (`--skip-download`): common options + cookies, `--no-playlist`, `--skip-download`,
  `--ignore-no-formats-error`, the same caption options, `--` URL. No `-f`/preset arguments needed. Run a
  resolve first (`Resolve(url, cookies)`) to get the `TranscriptInfo` and the track.
- Do not parse `requested_subtitles` (its `filepath` is wrong). The caption file is
  `TranscriptFiles.CaptionPath(work, track.Key)`; missing = failed/not available. `after_move` does **not** fire with
  `--skip-download` (only `after_video`), so no `moved` line in the transcript job; use the exit code + file.
- A caption failure under `-i` shows only as `WARNING: Unable to download video subtitles for '<key>': HTTP Error
  429: Too Many Requests` (exit 0). Feed it to the classifier to decide `Failed` vs retry (the pattern for "HTTP
  Error 429" should already classify as transient; check that a `WARNING:` line is considered).
- **Progress:** the caption download emits `dl` lines with `"i":{}` before `plan`. Check `ProgressTracker` ignores
  them (otherwise the row may flash "Downloading 100%" before the real download).
- yt-dlp with `--print` is quiet: "There are no subtitles for the requested languages" is not printed.

Still to design/build (per PLAN §5.8, §6.2, §8):

- Contracts: `TranscriptState` (`None | Queued | Fetching | Ready | NotAvailable | Failed`), optional
  `transcript`, `transcriptState`, `transcriptPath`, `transcriptError { code, args, message }` on the item DTO;
  `transcript` on add-items and watcher create/patch requests and on the watcher DTO; `saveTranscript` in settings
  DTO; route constants for `POST /items/{id}/transcript` and `POST /items/transcript` (body `{ ids[] }`).
- Persistence: `items` columns (transcript flag, state, path, attempt, next attempt, error code/args/message),
  `watchers.transcript`, setting `saveTranscript` (default off, not stored unless changed). Regenerate `Initial`.
- Scheduler: transcript job kind, same 2 slots and queue blocks, after waiting downloads, own retry counter and
  backoff; crash recovery `Fetching` → `Queued`. Item `state` stays `Completed`.
- Download completion: after `moved`, parse the caption, write the `.md` with `TranscriptFiles.Encoding`, delete
  the caption file; never fail the item for it.
- `DELETE /items/{id}?deleteFiles=true` deletes the transcript.
- FakeYtDlp scenarios: manual VTT (plain), rolling automatic VTT (copy from the fixtures), no captions,
  `--skip-download`, caption 429 warning (exit 0, no file). The fake must honour `-P subtitle:` / `-o subtitle:`.
- Command builder snapshot tests: a download with a transcript, the `--skip-download` caption job.
- A Core `AddTranscripts()` extension when something needs DI (the Core types are static/pure today).

## Part 3: UI

Per issue §7: Add dialog and watcher editor checkbox under Quality ("Save a transcript (text file for reading or AI
tools)", from the setting); Settings → Downloads group "Transcripts and subtitles"; optional **Transcript** column
(off by default) with an icon per state; row context menu "Open transcript" / "Get transcript" / "Get transcript
again" (multi-select); Details → General line with Open · Show in folder / Not available / error + Try again.
Strings in both `.resx`. App tests under `tr-TR`. Screenshots under `docs/screenshots/114/`.

## Open risks / questions for the user

- Header labels in the `.md` are English (`Channel`, `Uploaded`, `Captions`, `## Description`, `## Transcript`),
  whatever the UI language. Localizing them would make the engine write UI-language text.
- A manual track in a language other than the original is not used (e.g. a Turkish video with only English manual
  captions and no `tr-orig` → `NotAvailable`).
- Without `language`, no original-audio mark and several `-orig` tracks, the selection gives up (`NotAvailable`).
- `>>` speaker marks start a new paragraph; broadcast CC1 tracks put them on most lines, so their paragraphs are
  short.
- With cookies yt-dlp uses other player clients; whether captions then need a PO token was not tested.

## Manual checks for the final PR

- A public video with manual captions, one with automatic only, a Turkish one: `.md` next to the video, no
  `captions.*.vtt` left in the work folder.
- A members-only video with login, transcript on (then "Get transcript again"); and logged out → transcript `Failed`
  (auth).
- Captions with cookies on a public video: look for PO-token warnings in the job log.
- "Get transcript" on ~20 completed items at once: they run two at a time after any waiting downloads; a 429 goes
  back to `Queued` with backoff; items stay `Completed`.
