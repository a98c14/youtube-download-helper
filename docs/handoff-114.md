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

## User decisions after part 1

- **Captions are never fetched in the download's run.** The download command is unchanged (no caption options, no
  `-i`). A download with `transcript: true` completes as usual, then the engine queues the same `Transcript` job used
  for past items. Reason: keeps `-i` off downloads; costs one extra yt-dlp run per video. PLAN.md §5.8 and the spike
  doc (decisions 4, 7, 8) say so. The issue's "download with a transcript" command snapshot is replaced by the
  `Captions_*` snapshots plus `A_download_never_has_caption_options` (the PR must say this).
- `.md` labels stay fixed English (PLAN.md §5.8).

## Part 2 (done): job kind, persistence, API, FakeYtDlp

State: `dotnet build -c Release` succeeds (warnings as errors). ArchTests 11, Core 737, Engine 155, Client 31, all
passed; Core/Engine/Client also all passed under `--culture tr-TR`.

### Done

- **Contracts:** `Transcripts/TranscriptState.cs` (`None|Queued|Fetching|Ready|NotAvailable|Failed`),
  `Transcripts/TranscriptDtos.cs` (`TranscriptRequest(Ids)`, `TranscriptCodes.WriteFailed|NoFile`). Optional fields
  at the end of existing records: `ItemInfo.Transcript`, `.TranscriptState`, `.TranscriptPath` (only while Ready),
  `.TranscriptError` (`EngineMessage`: why Failed, or why a Queued job waits); `AddItemsRequest.Transcript` (bool?,
  default = setting); `CreateWatcherRequest.Transcript` (bool?, default = setting), `WatcherPatch.Transcript`,
  `WatcherInfo.Transcript`; `SettingsInfo.SaveTranscript` / `SettingsPatch.SaveTranscript` (setting key
  `saveTranscript`, default off). Routes `ApiRoutes.ItemTranscript` (`/items/{id}/transcript`) and
  `ApiRoutes.ItemsTranscript` (`/items/transcript`).
- **Persistence:** `items`: `transcript`, `transcript_state`, `transcript_path`, `transcript_queued_at`,
  `transcript_attempt`, `transcript_wait` (`Core/Transcripts/TranscriptWait`: None/Retry/Auth/ToolFix),
  `transcript_next_attempt_at`, `transcript_error_category/code/args_json/message`, index on `transcript_state`;
  `watchers.transcript`; `EngineSettings.SaveTranscript`. `Initial` migration regenerated.
- **Queue actor** (`Core/Queue/QueueActor.Transcripts.cs`): tracks Completed items with a Queued/Fetching transcript
  (`QueueSnapshot.Transcripts`, oldest request first); `RequestTranscriptsAsync(ids)` (all or nothing, 404/409;
  Fetching ones left alone, others re-queued with attempt 0), `StartTranscriptAsync`, `CompleteTranscriptAsync`,
  `FailTranscriptAsync`, `InterruptTranscriptAsync`, `TranscriptRetryDueAsync`. Hooks: add with `Transcript` →
  `Queued`; `CompleteAsync` starts tracking it; `SkipAsync` → `None`; crash recovery and Pause all put `Fetching`
  back to `Queued`; `ReleaseWaitingAsync` releases Auth/ToolFix waits; `RemoveAsync(deleteFiles)` deletes the `.md`.
  Transcript changes publish `ItemUpdatedEvent` without a state change (so `item.updated` on SSE) and never touch
  `updated_at` (history order).
- **Scheduler** (`Core/Scheduling/Scheduler.Transcripts.cs`): same slots, blocks and YouTube start spacing; starts
  only when no Queued download is left without a slot; resolve → `CaptionSelector` (no track = `NotAvailable`) →
  `YtDlpCommandBuilder.Captions(itemId, url, track, cookies)` → `.md` via `TranscriptMarkdown` at
  `TranscriptFiles.PathFor(file_path)` (folder created if the video is gone) → caption file and work folder deleted.
  Missing caption file + `WARNING: Unable to download video subtitles` → that line classified as `ERROR:` (429 →
  transient retry); no warning → `NotAvailable`. Normal classifier/`RetryPolicy` with `transcript_attempt`; an
  unexpected exception fails the transcript (`error.unknown`). Job stop rule per kind. Log:
  `logs\jobs\<id>-transcript-<attempt>.log`.
- **Engine:** `POST /items/{id}/transcript`, `POST /items/transcript` (`202` queued, `204` nothing queued, `400`
  without ids, `404`, `409`); `transcript` defaults from the setting in `ItemAdder` and watchers POST; settings and
  watcher PATCH; `ApiMapper` fills the new fields.
- **Client:** `EngineClient.GetTranscriptAsync(id)`, `GetTranscriptsAsync(ids)`; everything else through the DTO
  fields above. `EngineStore` needed no change (`item.updated` of a history item already upserts it in `History`).
- **FakeYtDlp:** URL params `captions=manual|auto|429|none` (default none; manual = manual `en` + automatic
  `en-orig`/`de`; auto = automatic only; 429 = every caption request fails), `captionsfile=<path>` (its content
  overrides `captions`, read per run), `language`, `description`. Honours `--write-subs`/`--write-auto-subs`,
  `--sub-langs` (full-match regexes), `--sub-format`, `-P subtitle:`, `-o subtitle:`, `--skip-download`, `-i` (429 =
  `WARNING:` exit 0; without `-i` `ERROR:` exit 1). Writes part 1's fixtures, embedded (`WithCulture="false"`).
- **Tests:** Core `Scheduling/TranscriptJobTests.cs` (12, all pass), `Runner/YtDlpCommandBuilderTests` (`Captions_*`
  snapshots, `A_download_never_has_caption_options`), `Watchers/WatcherPollerTests` (flag stored/editable/applied);
  Engine `Endpoints/TranscriptEndpointTests.cs` (SSE states, codes, setting default) and
  `WatchersEndpointTests.The_transcript_flag_defaults_to_the_setting_and_can_be_changed`; Client
  `EngineClientTests.Transcripts_can_be_asked_for_with_a_download_and_for_completed_items`. That test first timed
  out: its two items downloaded at once to the same final path (same fake title), and FakeYtDlp's final move crashed
  one of them (`WaitingToolFix`, `error.toolBroken.crashed`). Fixed with distinct `title=` params; the wait helper
  now fails with the last seen item instead of a bare timeout.
- **FakeYtDlp README:** URL params `captions`, `captionsfile`, `language`, `description`; a Captions section for the
  subtitle options, `-i` and `--skip-download`; the same-path note above.

### PR notes (for part 3's PR)

- The issue's "download with a transcript" command snapshot is replaced by the `Captions_*` snapshots plus
  `A_download_never_has_caption_options` (captions never in the download's run; see the user decisions above).
- The `204` rule: `POST /items/transcript` returns `204` when nothing was queued (all asked items already Fetching).
- No new seams.

### Driving transcript states with `scripts/Start-DevApp.ps1` (part 3 screenshots)

Add with "transcript" on, or "Get transcript" on a completed item, with URLs such as
`https://fake.test/success?id=shot0000001&captions=auto` (Ready, rolling automatic), `…&captions=manual` (Ready,
manual), `…&captions=none` (NotAvailable), `…&captions=429` (Queued with the rate-limit error during the backoff,
Failed after 30 s → 2 m → 10 m → 30 m). `captionsfile=<path>` switches the mode between runs. Real
`youtube.com/watch?v=` URLs map to `success` without captions (NotAvailable).

## Part 3: UI

Per issue §7: Add dialog and watcher editor checkbox under Quality ("Save a transcript (text file for reading or AI
tools)", from the setting); Settings → Downloads group "Transcripts and subtitles"; optional **Transcript** column
(off by default) with an icon per state; row context menu "Open transcript" / "Get transcript" / "Get transcript
again" (multi-select); Details → General line with Open · Show in folder / Not available / error + Try again.
Strings in both `.resx`. App tests under `tr-TR`. Screenshots under `docs/screenshots/114/`.

## Open risks / questions for the user

- Header labels in the `.md` are English whatever the UI language: decided by the user (kept).
- A manual track in a language other than the original is not used (e.g. a Turkish video with only English manual
  captions and no `tr-orig` → `NotAvailable`).
- Without `language`, no original-audio mark and several `-orig` tracks, the selection gives up (`NotAvailable`).
- `>>` speaker marks start a new paragraph; broadcast CC1 tracks put them on most lines, so their paragraphs are
  short.
- With cookies yt-dlp uses other player clients; whether captions then need a PO token was not tested.

## Manual checks for the final PR

- A public video with manual captions, one with automatic only, a Turkish one, with "transcript" on: the download
  completes first, then the transcript job (Fetching, Ready); `.md` next to the video, no `captions.*.vtt` left; the
  download's job log has no caption options.
- The caption job relies on the spike's `-i` behaviour with `--skip-download` (429 = warning, exit 0): confirm once
  on a real 429 if one shows up.
- A members-only video with login, transcript on (then "Get transcript again"); and logged out → transcript `Failed`
  (auth).
- Captions with cookies on a public video: look for PO-token warnings in the job log.
- "Get transcript" on ~20 completed items at once: they run two at a time after any waiting downloads; a 429 goes
  back to `Queued` with backoff; items stay `Completed`.
