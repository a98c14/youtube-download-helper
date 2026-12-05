# Spike: captions for transcripts

Issue #114 · run 2026-12-05 · harness: two throwaway PowerShell scripts in a scratch folder (a `-J` summarizer and
a runner that starts yt-dlp the way the engine does: `ProcessStartInfo.ArgumentList`, `PYTHON*` removed, both
streams read as UTF-8). Nothing of the harness is kept; the captures that matter are test fixtures.

Plan references: §2 (subtitles were a v2 non-goal), §5.1, §5.4 (runner, `moved`, paths), §5.8 (the new
transcripts section, which holds the decisions below).

## Result

| Question | Answer |
|---|---|
| Original language? | `language` in `-J` (`en`, `en-US`, `tr`). **Missing on older videos** ("Me at the zoo", NASA ScienceCasts). Videos with dubbed audio tracks also mark the original audio format with `language_preference: 10`. |
| Original speech-recognition (ASR) track vs translations? | **`<lang>-orig`** in `automatic_captions` (`en-orig`, `tr-orig`, named "English (Original)"). Every other automatic key is a translation (`&tlang=` in its URL), except the plain `<lang>` of the original language, which is the same track again plus an HLS copy. A video with dubbed audio tracks has one `-orig` per audio language (21 on a NASA broadcast), so `-orig` alone is not enough: match it to the language. |
| Manual track keys? | The language (`en`, `de-DE`, `es-419`), or, for a **named** track, the language plus YouTube's track id: `tr-KZrcWfPZoKc` ("Turkish - Türkçe"), `en-uYU-mmqFLq8` ("English - CC1"), `en-JkeT_87f4cc` ("English - DTVCC1"). Several manual tracks can share a language. `live_chat` appears in `subtitles` on stream replays (ext `json`, no `vtt`). |
| Old videos without `language`? | `automatic_captions` holds only HLS (`m3u8_native`) `vtt` entries in the manual tracks' languages; downloaded, they are the manual text, not ASR. No `-orig`. |
| Rolling VTT? | Automatic tracks are always rolling (below). **Broadcast manual tracks (`CC1`) are rolling too**, with `<c>` timing per syllable and `&gt;&gt;` speaker marks. Uploaded manual tracks are plain cues. |
| Duplicate-removal rule | **A cue's first line is dropped when it is not blank and equals the last line taken; its other non-blank lines are new.** Held on 4 rolling tracks (17,700 cues): every non-blank first line equalled the previous new line, nothing else repeated. |
| Caption download without cookies | **Works** for manual and automatic tracks (public videos). yt-dlp used the `tv_samsung`/`visionos` clients; **no PO-token warning** appeared. With cookies yt-dlp picks other clients, which may need a subtitles PO token: not tested (no account here), a manual check. |
| A caption 429 | Not observed for real. Forced with `--load-info-json` and a caption URL answering 429: **without `-i` the whole run fails** (yt-dlp raises a download error for the subtitle; normally that aborts the video). **With `-i` (`--ignore-errors`)** it is only `WARNING: Unable to download video subtitles for 'en': HTTP Error 429: Too Many Requests`, the video downloads, and the exit code is 0. |
| `-i` and real errors | Still `ERROR:` and exit 1 (unavailable video, "Requested format is not available"), so the classifier sees the same as today. |
| `--skip-download --write-subs` output | With `--print` (quiet) nothing but the prints; without it, `[info] <id>: Downloading subtitles: <key>`, `[info] Writing video subtitles to: …`, `[download]` lines and `[MoveFiles] Moving file … to …`. **Format selection still runs**: an unavailable format fails it unless `--ignore-no-formats-error` (then a `WARNING: Requested format is not available` and the captions are still written). |
| `-P subtitle:` / `-o subtitle:` | **Both work, with and without `--skip-download`.** `-P subtitle:<work> -o subtitle:captions.%(ext)s` → `<work>\captions.<key>.vtt` (yt-dlp inserts the key). The video still goes to `-P home:`. Without them the caption goes next to the video (`home`), with the title in its name. |
| `%(requested_subtitles)j` | `{"<key>": {"ext", "url", "name", "filepath", …}}`, but **`filepath` is wrong**: it is the default name in the temp folder (`<work>\<Channel>\<date> - <title>.<key>.vtt`), not where the file ends up after `-o subtitle:`/`MoveFiles`. `after_move:` does not fire with `--skip-download`; `after_video:` does. So the engine does not read paths from yt-dlp: the file is `<work>\captions.<key>.vtt`, and a missing file means no caption. |
| `--sub-langs` | A regular expression matched against the **whole** key (`en` does not also fetch `en-orig`). |
| A track that isn't there | `--sub-langs en-orig` on a video without captions: exit 0, nothing printed (quiet), no file. |
| Progress lines | The caption download emits `dl` progress lines with an **empty `i` object** (`"i":{}`), before the `plan` line. |
| Non-ASCII | Turkish title, channel and text are fine in the VTT (UTF-8) and in the paths; `?` in a title becomes `？` in yt-dlp's file names (irrelevant with `captions.%(ext)s`). |

## Environment

| | |
|---|---|
| OS | Windows 11 Pro 10.0.26300, x64 |
| yt-dlp | 2026.11.23 (the managed one in `%LOCALAPPDATA%\YoutubeDownloadHelperData\tools`). The older 2026.10.26 in `C:\tools` failed the JS challenges with the managed Deno 2.9.8 (`a.addOnDisposeCallback is not a function`), so formats were missing; captions were listed anyway. |
| Deno / ffmpeg | 2.9.8 / 2026-12-02 build (managed) |
| Cookies | none |

## Videos

| Video | Why | `language` | `subtitles` | `-orig` |
|---|---|---|---|---|
| [`dQw4w9WgXcQ`](https://www.youtube.com/watch?v=dQw4w9WgXcQ) Rick Astley | manual + automatic | `en` | `en`, `de-DE`, `ja`, `pt-BR`, `es-419` | `en-orig` + 158 translations |
| [`60xESZ4Pku4`](https://www.youtube.com/watch?v=60xESZ4Pku4) Barış Özcan, "Apple Bu Kez Neyden Vazgeçti?" | Turkish, non-ASCII title and channel, 7 chapters | `tr` | `en-eEY6OEpapPo`, `tr-KZrcWfPZoKc` | `tr-orig` |
| [`jNQXAC9IVRw`](https://www.youtube.com/watch?v=jNQXAC9IVRw) Me at the zoo | no `language`, 3 chapters | – | `en`, `de` | none (HLS `en`, `de`) |
| [`o4FSg-90XlA`](https://www.youtube.com/watch?v=o4FSg-90XlA) NASA ScienceCasts | no `language` | – | `en` | none (HLS `en` = the manual text) |
| [`pAKqJxuxDgk`](https://www.youtube.com/watch?v=pAKqJxuxDgk) NASA "Artemis Acceleration" | 2 h, rolling manual CC1 | `en` | `en-uYU-mmqFLq8` (CC1), `en-JkeT_87f4cc` (DTVCC1) | `en-orig` |
| [`I_GUQdY01b0`](https://www.youtube.com/watch?v=I_GUQdY01b0) NASA special event | dubbed audio tracks | `en-US` | as above | 21 (`ar-orig` … `en-orig` … `uk-orig`) |
| [`nfhDuOHMp0A`](https://www.youtube.com/watch?v=nfhDuOHMp0A) NASA broadcast | stream replay | `en` | as above + `live_chat` | `en-orig` |
| [`ykA6lBQyW-k`](https://www.youtube.com/watch?v=ykA6lBQyW-k) piano music | **no captions at all** | – | – | none (`automatic_captions` empty) |

## Rolling captions

An automatic track (start of `en-orig` of Rick Astley; `tr-orig` and the NASA tracks look the same):

```
00:00:18.800 --> 00:00:21.790 align:start position:0%
 
We're<00:00:19.039><c> no</c><00:00:19.359><c> strangers</c><00:00:19.840><c> to</c>

00:00:21.790 --> 00:00:21.800 align:start position:0%
We're no strangers to
 

00:00:21.800 --> 00:00:25.950 align:start position:0%
We're no strangers to
love.<00:00:22.800><c> You</c><00:00:23.039><c> know</c><00:00:23.279><c> the</c><00:00:23.600><c> rules</c><00:00:24.320><c> and</c><00:00:24.640><c> so</c><00:00:25.199><c> do</c>
```

- Every cue has two lines. The blank ones hold a single space (so they don't end the cue).
- A **word cue** shows the previous line again on top (plain text) and the new line below, with an inline
  timestamp before each word and `<c>` spans. A one-word line has no inline timestamp.
- After each word cue, a **10 ms cue** shows the finished line above a blank line.
- After a pause the top line is blank instead (nothing to roll over).
- Broadcast CC1 tracks have the same shape, split per syllable (`ac<…><c>co</c><…><c>mp</c>…`), with `&gt;&gt;` at
  a speaker change.

Cue shapes counted on the four rolling tracks:

| Track | Cues | first line = previous new line | first line blank | 10 ms cues (last line blank) | mismatches |
|---|---|---|---|---|---|
| Rick Astley `en-orig` (full) | 103 | 43 | 9 | 51 | 0 |
| Barış Özcan `tr-orig` (full) | 1,081 | 540 | 1 | 540 | 0 |
| NASA `en-orig` (2 h) | 7,491 | 3,705 | 41 | 3,745 | 0 |
| NASA `en-uYU-mmqFLq8` CC1 (2 h) | 8,955 | 4,391 | 88 | 4,476 | 0 |

**Rule** (`TranscriptLines`): in a rolling track (one with inline timestamps), drop a cue's first line if it is
not blank and equals the last line taken; every other non-blank line of the cue is new and starts at the cue's start.
Only the first line is compared, so a line really said twice in a row ("never gonna" / "never gonna") survives.
Plain (uploaded manual) tracks are not deduplicated: their repeats are real ("D. U. O." twice in the Turkish video).

The detection is by content, not by manual/automatic: CC1 is a manual track and rolling.

## Commands

The engine passes the track it picked from the resolve JSON (§5.8), never `all`:

```
# the caption options as first tested, added to the download command (NOT used: see decision 4)
-i --write-subs|--write-auto-subs --sub-langs <escaped key> --sub-format vtt
-P subtitle:<work folder> -o subtitle:captions.%(ext)s

# the transcript job, for every transcript (after a resolve)
--skip-download --ignore-no-formats-error -i --write-subs|--write-auto-subs --sub-langs <escaped key>
--sub-format vtt -P subtitle:<work folder> -o subtitle:captions.%(ext)s  (+ the common options, cookies)
```

Output with the progress template, a download with a manual track (paths shortened):

```
YDH1 {"k":"dl","p":{"status": "downloading", "downloaded_bytes": 440, …},"i":{}}
YDH1 {"k":"dl","p":{"status": "finished", "downloaded_bytes": 440, "total_bytes": 440, …},"i":{}}
YDH1 {"k":"plan","i":{"id": "jNQXAC9IVRw", … "format_id": "140", "ext": "m4a", …},"rf":[]}
YDH1 {"k":"dl","p":{"status": "downloading", …},"i":{"id": "jNQXAC9IVRw", "format_id": "140"}}
…
YDH1 {"k":"moved","i":{"id": "jNQXAC9IVRw", "filepath": "…\\home\\jawed\\2005-04-24 - Me at the zoo.m4a"}}
files: home\jawed\2005-04-24 - Me at the zoo.m4a, work\captions.en.vtt
```

A forced caption 429 (`--load-info-json` with the caption URL replaced by one that answers 429):

```
# no -i: the subtitle error is a download error; with --load-info-json yt-dlp retries from the URL, which
# shows that the video would otherwise have failed (with a broken URL: exit 1, no video)
WARNING: The info failed to download: Unable to download video subtitles for 'en': HTTP Error 429: Too Many Requests; trying with URL …
# -i: a warning, the video downloads, exit 0, no caption file
WARNING: Unable to download video subtitles for 'en': HTTP Error 429: Too Many Requests
```

## Decisions (merged into PLAN.md §5.8)

1. One track, chosen by the engine from the resolve JSON (`CaptionSelector`): the original language (`language`,
   else the original audio format's, else the only `-orig` track's, else the first manual track's); a manual track
   in that language (exact tag first, then same primary language; the first in yt-dlp's order) over the `-orig`
   track; nothing else. No track → `NotAvailable`.
2. `--write-subs` **or** `--write-auto-subs`, never both (with both, a manual and an automatic track of the same key
   would compete); `--sub-langs` is the regex-escaped key; `--sub-format vtt`.
3. Files: `-P subtitle:<work folder> -o subtitle:captions.%(ext)s` → `<work>\captions.<key>.vtt`. The engine reads
   that path; it does not use `requested_subtitles`.
4. **Captions are never fetched in the download's run** (decided by the user after the spike). A download with
   "transcript" on completes as usual, and then the engine queues the same caption job it runs for past items. This
   keeps `-i` off downloads (where it could hide other errors) at the cost of one extra yt-dlp run (resolve +
   caption request) per video. `-i` stays on the caption job, where a caption failure shows as the missing file plus
   the `WARNING: Unable to download video subtitles …` line (classified like other errors).
5. The caption job uses `--skip-download --ignore-no-formats-error`, so it works when formats are broken.
6. Parsing: rolling detection by inline timestamps, the first-line rule above, tags stripped, entities decoded,
   `>>` speaker marks become paragraph breaks.
7. The `dl` lines of a caption download have an empty `i`. Since captions are not fetched in the download's run
   (and the caption job has no progress template), the progress tracker never sees them.
8. The `.md` labels (`Channel`, `Uploaded`, `Captions`, `## Description`, `## Transcript`) are fixed English,
   whatever the UI language (decided by the user).

## Fixtures

`tests/YoutubeDownloadHelper.Core.Tests/Transcripts/Fixtures/`: each VTT has a `NOTE` block with its source and how
it was trimmed, each JSON a `_fixture_note`. The JSON is cut down to the fields the transcript code reads, without
caption/format URLs (they hold a signature and the client IP) and with only the `vtt` caption formats.

| File | Source |
|---|---|
| `artemis-acceleration.en-orig.vtt` | NASA `pAKqJxuxDgk`, automatic, 0:00–3:00 and 1:15:03–1:17:00 (cut after a pause) |
| `artemis-acceleration.en-cc1.vtt` | same video, manual CC1 (rolling), 0:00–2:30 |
| `apple-duo.tr-orig.vtt` | Barış Özcan `60xESZ4Pku4`, automatic Turkish, 0:00–1:00 |
| `apple-duo.tr-manual.vtt` | same video, manual Turkish, 0:00–1:00 |
| `me-at-the-zoo.en.vtt` | `jNQXAC9IVRw`, manual, whole track |
| `*.json` | the resolve JSON of `pAKqJxuxDgk`, `I_GUQdY01b0`, `60xESZ4Pku4`, `jNQXAC9IVRw`, `ykA6lBQyW-k`, `dQw4w9WgXcQ` |

## Not verified here (manual checks)

- **Members-only captions with cookies.** Steps: log in (Settings → Account) with an account that is a member of a
  channel; add a members-only video with "Save a transcript" on; expect `Completed` with a `.transcript.md`. Then
  "Get transcript again" on it. Repeat logged out: expect transcript `Failed` with an auth error (or the download
  itself failing first).
- **Captions with cookies on a public video**: check the job log for `PO Token` / "subtitles may be missing"
  warnings; yt-dlp uses other player clients with cookies.
- **A real 429** on timedtext (e.g. "Get transcript" on ~20 completed items at once): the transcript should go
  `Queued` again with backoff, not `Failed` at once, and the video items stay `Completed`.
