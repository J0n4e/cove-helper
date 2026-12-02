# Cove Helper (Emby server plugin)

Server-side helper for the Cove app on Emby 4.9 / 4.10. Everything works for **every** Emby client; Cove uses the extras when the plugin is present but never requires it.

Formerly **Pause Keeper** (v0.1–v0.2). All Pause Keeper features are included as the "Pause Keeper" section.

## What it does

- **Pause Keeper** – Emby ends a play session ~60 s after the last ping and reports "playback stopped" while you are merely paused (many clients stop pinging while paused). Cove Helper keeps paused sessions alive (`PlaySessionInfo.Ping` every 20 s, no playback events emitted). After *Max pause minutes* (default 120) it stops the player remotely (optional on-screen message) or lets Emby end the session.
- **Resume Keeper** – when you stop a movie or episode before the library's *min resume percentage* (Library → Advanced, default 5 %), Emby saves position 0 and the item never shows in Continue Watching. Cove Helper writes the stopped position back (only if ≥ *Minimum position*, default 60 s, below 90 % of the runtime, and Emby did not mark it played), so it resumes on every device. Played status is never changed. Log: `CoveHelper: kept resume point …`.
- **Subtitle Watcher** – watches the folders of all video libraries. When a subtitle file (`.srt .ass .ssa .vtt .sub .idx .sup .smi`) is created or renamed next to a video (or in a subfolder of it, e.g. `Subs/`), the video is scanned 10 s later – the same as the item's *Scan for new and updated files* (metadata and images are not replaced), so the subtitle appears without a library scan. Log: `CoveHelper: new subtitle <file>, refreshing <item>`. If the folder watcher can't start (e.g. inotify limit in Docker: `fs.inotify.max_user_watches`), the settings page shows *Subtitle watcher: not available (…)* and everything else keeps working; library folders are re-read every 30 minutes.
- **New Items** – when a movie, an episode or a new series is added to any library, apps signed in to Emby (Cove) are told right away over Emby's WebSocket (message `CoveHelperItemsAdded`). Cove Helper waits until the item has settled (no change for *Settle time*, default 60 s, and real metadata instead of the file name – at most 10 extra minutes), merges the same media found in several libraries within 6 h into ONE event (movies: same Imdb/Tmdb/Tvdb id; episodes: same series id + season + episode; otherwise same name + year + type), groups everything settled within 10 s into one message, and sends each user only the items they can see. Trailers/extras, virtual (missing) items and folders other than series are ignored. The last 200 events are kept in `newitems.json` in the plugin's data folder (survive a restart) for `GET /CoveHelper/Added`. Log: `CoveHelper: New Items sent N item(s) (…)`.
- **Playback Insight** – `GET /CoveHelper/Playback/Insight`: server load, hardware transcoding, tone mapping, user limits and subtitle costs for one item before playback (see below).
- **Library Stats** – pre-computes Cove's Insights, Year in review and Cleanup every night so those pages open instantly (see below).
- **Automatic updates** – 2 minutes after Emby starts and then every 6 hours it checks the latest GitHub release of this repo. A newer version is installed only if its signature is valid (see below). Emby then shows "restart required"; with *Restart Emby automatically* on, Cove Helper restarts Emby as soon as nobody is playing anything.
- **Info for apps** – `GET /CoveHelper/Info` (any signed-in user) tells Cove the version and capabilities:
  ```json
  {"Name":"Cove Helper","Version":"0.3.0-beta.6","Capabilities":["pauseKeeper","autoUpdate","manage","resumeKeeper","subtitleWatcher","newItems"],
   "PauseKeeper":{"Enabled":true,"Running":true,"MaxPauseMinutes":120,"StopPlayerAtMax":true,
                  "SessionsKeptAlive":3,"PlayersStopped":0,"PausedNow":1}}
  ```
  `GET /CoveHelper/Status` (admins) is the full live status used by the settings page; `POST /CoveHelper/Update/Check` (admins) runs an update check now.

## Install (Unraid / Docker, once)

1. **Delete the old `PauseKeeper.dll`** from `/mnt/user/appdata/emby/plugins` (Pause Keeper and Cove Helper must not run together – both would keep sessions alive and stop players).
2. Copy `CoveHelper.dll` (from the [releases](https://github.com/J0n4e/cove-helper/releases), betas only until 0.3.0 is released) to `/mnt/user/appdata/emby/plugins` (`/config/plugins` inside the container).
3. Restart the Emby container once.
4. Dashboard → Plugins → **Cove Helper**: the status boxes show "Running" and the installed version. If you still see an old page, reload with ⌘⇧R or use a private window (browser cache).

From then on updates are automatic – no more copying dlls.

Old Pause Keeper settings are not carried over (new plugin ID); the defaults are the same, re-enter them if you had changed any.

## Settings

| Setting | Default | |
|---|---|---|
| Install updates automatically | on | Scheduled checks (2 min after start, every 6 h). *Check now* works even when off. |
| Restart Emby automatically after an update | on | Only when no session is playing (checked every minute). Off: restart yourself when the dashboard says so. |
| Get beta versions | off | Also install test versions `X.Y.Z-beta.N` (see below). |
| Enabled (Pause Keeper) | on | Keep paused sessions alive. |
| Max pause minutes | 120 | 0 = unlimited. |
| Stop the player when the max pause time is reached | on | Only apps that accept remote control. |
| Show a message before stopping / Message | on | |
| Verbose logging | off | |
| Notify apps about new items | on | New Items (WebSocket + `/CoveHelper/Added`). |
| Settle time (seconds) | 60 | Wait this long after an item's last change before announcing it. |

## Beta channel

Releases are either **official** (`vX.Y.Z`, the GitHub "latest" release) or **beta** (`vX.Y.Z-beta.N`, GitHub pre-release, never "latest").

- *Get beta versions* **off** (default): only official releases are installed (the latest non-beta release).
- **On**: the newest non-draft release including pre-releases is installed (`/releases?per_page=20`).
- Order: `0.3.0-beta.1 < 0.3.0-beta.2 < … < 0.3.0 < 0.3.1-beta.1`. A beta is older than the final release of the same number.
- Turning betas off while running a beta never downgrades: you stay on the beta ("You're on a beta; the next official release will replace it") until an official release newer than it appears.
- `/CoveHelper/Info` reports the full version, e.g. `0.3.0-beta.1`.

## How updates are verified

Each release carries `CoveHelper.dll` and `CoveHelper.dll.sig`: an RSA-3072 PKCS#1 v1.5 / SHA-256 signature made with a private key that never leaves the maintainer's machine. The plugin has the public key built in and installs a download only if the signature matches the exact dll bytes; anything unsigned, altered or signed with another key is rejected ("Signature invalid — not installed"). It writes `CoveHelper.dll.new` next to the running dll and then replaces `CoveHelper.dll`; if replacing fails, the verified `.new` file is left in place and the error is logged. Every step is logged with the prefix `CoveHelper:` in the Emby log.

Publishing: set `Version`/`InformationalVersion` (e.g. `0.3.0-beta.2`) and `AssemblyVersion`/`FileVersion` (`0.3.0.0`) in `CoveHelper/CoveHelper.csproj`, commit, then `scripts/release.sh 0.3.0-beta.2 [notes.md]` (beta → pre-release) or `scripts/release.sh 0.3.0` (official → latest).

## API for Cove

All endpoints need an Emby access token (`X-Emby-Token`). Field names are stable.

- `GET /CoveHelper/Info` (any signed-in user)
  `{"Name","Version","PluginId":"4918235a-c0e2-445d-9b1d-8d8e8b9d472d","SettingsSchema":2,"Capabilities":["pauseKeeper","autoUpdate","manage","resumeKeeper","subtitleWatcher","newItems"],"PauseKeeper":{"Enabled","Running","MaxPauseMinutes","StopPlayerAtMax","SessionsKeptAlive","PlayersStopped","PausedNow"},"ResumeKeeper":{"Enabled":bool,"MinResumeSeconds":int,"KeepResumeForPlayed":bool,"ResumePointsKept":long},"SubtitleWatcher":{"Enabled":bool,"Running":bool,"Folders":int,"Scans":long},"NewItems":{"Enabled":bool,"DelaySeconds":int,"Sent":long}}`
  `resumeKeeper` / `subtitleWatcher` / `newItems` are listed only while their setting is on (0.3.0-beta.5+ / newItems 0.3.0-beta.6+). SettingsSchema 2 since 0.3.0-beta.6 (adds `NotifyNewItems`, `NotifyDelaySeconds`).
- `GET /CoveHelper/Status` (admin)
  `{"Name","Version","PauseKeeper":{"Running","Enabled","MaxPauseMinutes","StartedUtc","SessionsKeptAlive","TotalPings","LastPingUtc","PlayersStopped","LastStopUtc","StopPlayerAtMax","Paused":[{"User","Device","Client","Item","PausedMinutes","Pings"}]},"ResumeKeeper":{"Enabled","Running","MinResumeSeconds","KeepResumeForPlayed","ResumePointsKept","LastResumeKeptUtc","LastItem","LastSkippedUtc","LastSkippedItem","LastSkippedReason","Error"},"SubtitleWatcher":{"Enabled","Running","Folders","Scans","LastSubtitleScan":{"File","Item","Utc"},"Error"},"NewItems":{"Enabled","Running","DelaySeconds","Pending","Sent","Deduplicated","LastSentUtc","LastItem","Error"},"Update":{"InstalledVersion","LatestSeenVersion","LastCheckUtc","LastResult","PendingVersion","RestartPending","AutoUpdate","AutoRestart","BetaUpdates","Channel":"stable|beta","OnBeta","CanSelfRestart","Checking"}}`
- `GET /CoveHelper/Added?since=<ISO-8601>&limit=<n>` (any signed-in user; limit default 50, max 200) – catch-up after the app was offline. Events newer than `since` (by the time Cove Helper announced them), only items the calling user can see, newest first:
  `{"Items":[<item>],"Now":"2026-11-29T12:00:00.000Z"}` – store `Now` and pass it as `since` next time.
- WebSocket message (Emby's normal `/embywebsocket` connection, every session of each user with at least one visible item):
  ```json
  {"MessageType":"CoveHelperItemsAdded","Data":{"Items":[
    {"Id":"12345","OtherIds":["12399"],"Name":"Pilot","Type":"Episode","Year":2004,"SeriesName":"Lost","SeriesId":"12000",
     "SeasonNumber":1,"EpisodeNumber":1,"DateCreated":"2026-11-29T11:58:02.000Z","LibraryNames":["TV","TV 4K"]}]}}
  ```
  `<item>` is the same object in both. `Id` = Emby item id (the first copy this user can see), `OtherIds` = other copies of the same media this user can see, `DateCreated` = when Emby added the file (UTC). `Type` is `Movie`, `Episode` or `Series`. Emby omits null fields (`Year`, `SeriesName`, `SeriesId`, `SeasonNumber`, `EpisodeNumber` – decode everything as optional). Up to 100 items per message. A copy found later in another library is merged into the stored event (visible in `/CoveHelper/Added`) but not pushed again.
- `POST /CoveHelper/Update/Check` (admin) – checks now (installs even if AutoUpdate is off); returns the `Update` object above.
- `POST /CoveHelper/Restart` (admin) – `{"Restarting":true}` (Emby restarts ~1 s later) or `{"Restarting":false,"Reason":"..."}` when Emby can't restart itself.

Settings are read/written with Emby's own `GET` / `POST /Plugins/4918235a-c0e2-445d-9b1d-8d8e8b9d472d/Configuration` (POST the full object). `SettingsSchema` in `/CoveHelper/Info` is bumped when these change:

| Property | Type | Default |
|---|---|---|
| `Enabled` | bool | `true` |
| `MaxPauseMinutes` | int | `120` |
| `VerboseLogging` | bool | `false` |
| `StopPlayerAtMax` | bool | `true` |
| `ShowStopMessage` | bool | `true` |
| `StopMessage` | string | `"Playback stopped after a long pause."` |
| `KeepShortResume` | bool | `true` |
| `MinResumeSeconds` | int | `60` |
| `KeepResumeForPlayed` | bool | `true` (SettingsSchema 6) |
| `WatchSubtitles` | bool | `true` |
| `NotifyNewItems` | bool | `true` |
| `NotifyDelaySeconds` | int | `60` (5–3600) |
| `AutoUpdate` | bool | `true` |
| `AutoRestart` | bool | `true` |
| `BetaUpdates` | bool | `false` |
| `FillMarkers` | bool | `true` |
| `FillCreditsFromSeason` | bool | `true` |
| `PlaybackInsight` | bool | `true` |
| `LibraryStats` | bool | `true` (SettingsSchema 5) |
| `SwitchNoticeEnabled` | bool | `false` (SettingsSchema 7) |
| `SwitchDeadline` | string `yyyy-MM-dd` (server-local) | `""` (nothing sent) |
| `SwitchNewServer` | string (name or address of the new server, used as `{newServer}`) | `""` → `the new server` (SettingsSchema 9) |
| `SwitchStartHeader` / `SwitchStartText` | string | see below |
| `SwitchEndHeader` / `SwitchEndText` | string | see below |
| `SwitchOnStart` / `SwitchOnEnd` | bool | `true` / `true` |
| `SwitchFrequency` | `"EveryPlay"` \| `"OncePerDay"` | `"EveryPlay"` (SettingsSchema 8; beta.12 configs become `EveryPlay`) |
| `SwitchDisplay` | `"UntilClosed"` \| `"Timed"` | `"UntilClosed"` (SettingsSchema 8) |
| `SwitchTimeoutSeconds` | int 5–120 (only `Timed`) | `15` |
| `SwitchExcludedUserIds` | string[] (Emby user Ids) | `[]` |

## Marker Filler (0.3.0-beta.7)

Adds **missing** intro / credits markers to Emby's own chapter store (`IItemRepository.SaveChapters`), so every client that reads `Chapters[].MarkerType` (`IntroStart`, `IntroEnd`, `CreditsStart`) via `/Users/{u}/Items/{id}?Fields=Chapters` benefits. Existing markers are never changed.

- Sources, in order: (1) chapter names in the file — intro: Intro, Opening, Opening Credits, Vorspann, Sigla … (first 35 %, 5 s–5 min, end = next chapter); credits: Credits, End Credits, Outro, Ending, Abspann, Générique, Generico, Aftiteling, Napisy, Титры … (second half, at most max(10 min, 25 %) before the end). (2) Episodes still without credits: median "seconds before the end" of ≥ 3 other episodes of the same season (not season guesses themselves) whose runtime is within ±10 %, and only when this episode is within ±10 % too. No audio fingerprinting.
- Runs as scheduled task **Cove Helper: fill missing markers** (daily 04:00, Dashboard → Scheduled Tasks) and 10 min after the last new/changed movie or episode.
- Settings: `FillMarkers` (default on), `FillCreditsFromSeason` (default on).
- Every added marker is recorded in the plugin data folder (`markers.json`). `POST /CoveHelper/Markers/Undo` (admin) removes only those and turns `FillMarkers` off → `{ItemsChanged, MarkersRemoved, FillMarkersTurnedOff, Error}`.
- `POST /CoveHelper/Markers/Run` (admin) queues the task; `GET /CoveHelper/Markers/{itemId}` (admin) → `{ItemId, IntroStart, IntroEnd, CreditsStart (seconds), IntroSource, CreditsSource}` (`emby` | `chapterName` | `season`).
- Info: capability `markers` while on, block `Markers {Enabled, FillCreditsFromSeason, IntrosFilled, CreditsFilled, LastRunUtc}`; Status: `Markers {Enabled, FillCreditsFromSeason, Running, Busy, IntrosFilled, CreditsFilled, LastRunUtc, LastRunItems, LastRunIntros, LastRunCredits, Error}`. SettingsSchema is now 3.
- Note: Emby's metadata refresh and its "Detect Episode Intros" task rewrite an item's chapter list and can drop plugin-added markers; the next run adds them again.

## Playback Insight (0.3.0-beta.8)

Server-side facts Emby's `POST /Items/{id}/PlaybackInfo` doesn't give, so an app can choose a play method/quality **before** playback and explain a transcode. Read from stored media info only (no ffprobe, no transcode test); cheap enough to call on every play.

`GET /CoveHelper/Playback/Insight?ItemId=<id>&MediaSourceId=<id>[&SubtitleStreamIndex=<n>]` (any signed-in user; 404 for items the user can't see or when the setting is off). `SubtitleStreamIndex` (optional) limits the subtitle advice to that track.

```json
{"Server":{"ActiveTranscodes":2,"ActiveStreams":3,"HardwareAcceleration":"None","HardwareDecodeCodecs":[],"HardwareEncode":false,
           "ToneMapping":false,"Busy":true,"BusyReason":"2 transcodes running without hardware encoding"},
 "User":{"CanTranscode":true,"CanRemux":true,"RemoteBitrateLimit":8000000,"IsRemote":true},
 "Source":{"Container":"mkv","Bitrate":24500000,
   "Video":{"Codec":"hevc","Profile":"Main 10","Level":153,"BitDepth":10,"Width":3840,"Height":2160,"Hdr":"HDR 10","DolbyVision":false},
   "Audio":[{"Index":1,"Codec":"truehd","Channels":8,"Language":"eng","IsDefault":true}],
   "Subtitles":[{"Index":2,"Codec":"PGSSUB","Language":"eng","IsExternal":false,"IsTextBased":false,"NeedsBurnIn":true,"ExtractionNeeded":false},
                {"Index":3,"Codec":"subrip","Language":"ger","Title":"Forced","IsExternal":true,"IsTextBased":true,"NeedsBurnIn":false,"ExtractionNeeded":false}]},
 "Advice":[{"Code":"remoteBitrateLimit","Text":"…"},{"Code":"serverBusy","Text":"…"},{"Code":"imageSubtitleBurnIn","Text":"…"},
           {"Code":"textSubtitleClientDraw","Text":"…"},{"Code":"hdrNoToneMapping","Text":"…"}]}
```

- **ActiveStreams**: sessions with something playing. **ActiveTranscodes**: of those, sessions whose `TranscodingInfo` re-encodes video or audio (a remux with both copied doesn't count).
- **Busy** = `ActiveTranscodes ≥ 2` and no hardware encoder, or `ActiveTranscodes ≥ 4` with one. `BusyReason` says which.
- **HardwareAcceleration**: framework of the enabled hardware video codecs (`VAAPI`, `QSV`, `NVENC`, `AMF`, `VideoToolbox`, `V4L2`, `MediaCodec`, `D3D11`, …), `None` when hardware acceleration is off/unavailable (incl. no Premiere), `null` if unknown. Read from Emby's internal codec manager by reflection (not in the plugin SDK), cached 5 min. `HardwareDecodeCodecs`: video formats with an enabled hardware decoder (`h264`, `hevc`, …). `HardwareEncode`: an enabled hardware encoder exists and *Enable hardware encoding* is on. `ToneMapping`: software tone mapping on, or hardware tone mapping on with a hardware encoder.
- **User**: `CanTranscode` = policy *Allow video playback that requires conversion*, `CanRemux` = *Allow video playback that requires conversion without re-encoding*, `RemoteBitrateLimit` = user limit, else the server's *Internet streaming bitrate limit* (bits/s, null = none), `IsRemote` = request not from the local network (same test Emby uses for the limit).
- **Source**: `Bitrate` of the media source (bits/s), `Hdr` null for SDR. Subtitles: `NeedsBurnIn` = picture subtitle (PGS, VobSub, DVB), `ExtractionNeeded` = embedded text track (the server extracts it on first use).
- **Advice** codes: `noTranscodePermission`, `remoteBitrateLimit` (remote and source above the limit), `serverBusy`, `imageSubtitleBurnIn`, `textSubtitleClientDraw`, `hdrNoToneMapping`. Texts are English, for logs/info panels; apps should switch on `Code`.
- Setting `PlaybackInsight` (default on). Info: capability `playbackInsight` while on, block `PlaybackInsight {Enabled, Requests}`; Status: `PlaybackInsight {Enabled, Requests, LastRequestUtc, ActiveTranscodes, HardwareAcceleration, Error}`. SettingsSchema 4.

## Library Stats (0.3.0-beta.9)

Cove's Activity → **Insights**, **Year in review** and **Cleanup** used to load everything on the Mac (one Playback Reporting request per user per active day, genre look-ups, one paged items call per user). Cove Helper now computes the same numbers on the server – same definitions, ported line by line into `LibraryStatsLogic.cs` (tested in `tests/StatsTest`) – and serves them instantly.

- Task **Cove Helper: library statistics** (Scheduled Tasks): daily 03:00, 30 min after the last added/removed movie, series or episode, on demand (`POST /CoveHelper/Stats/Refresh` or *Compute now*). Runs on a below-normal-priority thread; result kept in `librarystats.json` in the plugin's data folder (survives restarts).
- Plays: read **read-only** from Playback Reporting's `playback_reporting.db` (the rows its `PlayActivity`/`GetItems` endpoints return: type filter, *Ignore smaller than*, hidden users, the plugin's day boundaries), plays under 60 s dropped – as Cove does. Without Playback Reporting: `PlaybackReportingAvailable:false`, Insights empty, Year in review in the limited form (played items).
- Endpoints (all return `ComputedUtc` and `Stale`; `Ready:false` until the first run finished – Cove then keeps loading the old way):
  - `GET /CoveHelper/Stats/Insights?Range=month|year|all` (admins) – server-wide, all three ranges when `Range` is omitted.
  - `GET /CoveHelper/Stats/YearInReview?UserId=&Year=` (any user for themselves; admins for anyone). Admins with Playback Reporting get the plays; everyone else the limited version (Cove's rule).
  - `GET /CoveHelper/Stats/Cleanup?LibraryId=&Type=Movie|Series` (admins) – every movie and series in the caller's movie/TV/mixed/home-video libraries with every enabled user's watch state.
  - `POST /CoveHelper/Stats/Refresh` (admins).
- Full JSON contract: [`docs/stats-contract.md`](docs/stats-contract.md).
- Setting `LibraryStats` (default on). Info: capability `libraryStats` while on, block `LibraryStats {Enabled, ComputedUtc}`; Status: `LibraryStats {Enabled, Running, ComputedUtc, DurationSeconds, Items, PlaybackReportingAvailable, Error}`. SettingsSchema 5.
- Log: `CoveHelper: Library Stats done in N s: … plays …, … titles, … users`.

## Resume Keeper for rewatches (0.3.0-beta.11)

- Setting `KeepResumeForPlayed` (default on): a title already marked played (e.g. a movie watched before, rewatched for a few minutes) also gets its resume position kept. Only `PlaybackPositionTicks` is written; `Played`, `PlayCount` and `LastPlayedDate` are never changed, so it stays "watched".
- Same rules as for unplayed titles: at least `MinResumeSeconds`, below 90 % of the runtime, not played to completion; re-check after 5 s / 30 s.
- Emby 4.10.2's `/Users/{id}/Items/Resume` filters only `playbackPositionTicks > 0` (IsPlayed is not set), so such titles appear in Continue Watching.
- Off: skip reason `already watched (rewatch keeping off)`. Log line for a kept rewatch ends with `(rewatch)`.
- Info/Status `ResumeKeeper` block gains `KeepResumeForPlayed`. SettingsSchema 6.

## Server switch notice (0.3.0-beta.12)
For moving users off this Emby server to any new server (Jellyfin, Plex, another Emby, a new address, …). Off by default; first section of the settings page.
- When a user starts something (after ~3 s) and/or finishes something (plays ≥ 60 s), Emby shows an on-screen message (`ISessionManager.SendMessageCommand(null, sessionId, MessageCommand{Header, Text, TimeoutMs})` → GeneralCommand `DisplayMessage`, sent as the server) announcing the switch-off date.
- Never to admins or excluded users; only to sessions whose `SupportedCommands` contain `DisplayMessage` (Emby web, Emby for Android / Google TV, …); at most once per user, message type and server-local day when `SwitchFrequency` = `OncePerDay` (kept in `<plugin data>/serverswitch.json`, survives restarts); nothing without a deadline; stops by itself after the deadline day.
- Placeholders: `{date}` → `15 January 2027`, `{days}` → `23`, `{daysText}` → `23 days` / `1 day`, `{newServer}` → trimmed `SwitchNewServer`, or `the new server` when empty. Defaults (0.3.0-beta.14): start "Important: server change" / "This server will be switched off on {date}. Your new account is ready on {newServer}. Please message the admin to switch."; end "Reminder" / "Only {daysText} left until this server is switched off ({date}). Message the admin to get your {newServer} account.". Saved texts are kept as they are; only fresh installs (or emptied fields) get these defaults.
- `POST /CoveHelper/SwitchNotice/Test` (admin) sends the rendered start message (saved settings) to the caller's own active sessions → `{Sent, Sessions[], Reason?}`.
- Info: capability `serverSwitch` while on, block `ServerSwitch {Enabled, Deadline}`. Status: `ServerSwitch {Enabled, Running, Deadline, DeadlineText, DaysLeft, Inactive, SentToday, SentTotal, UsersStillOnEmby, LastSentUtc, LastSentTo, LastSkippedUtc, LastSkippedReason, Error}`. SettingsSchema 7.
- Log: `CoveHelper: Server switch notice (start|end) sent to <user> on <client>` / `… skipped <user>: <reason>`.

### Frequency and display time (0.3.0-beta.13, SettingsSchema 8)

- `SwitchFrequency`: `EveryPlay` (default) sends the start and end message on every play. Anti-spam: no second start message for the same session + item within 2 minutes (resume/restart storms); the end message still needs a play of ≥ 60 s. `OncePerDay` keeps the beta.12 behaviour (once per user, message type and day). Existing configs without the key become `EveryPlay`.
- `SwitchDisplay`: `UntilClosed` (default) sends `TimeoutMs = null`; `Timed` sends `TimeoutMs = SwitchTimeoutSeconds × 1000`.
- Why: Emby web 4.10.2 handles `DisplayMessage` in `/web/modules/common/input/api.js` (`displayMessage(cmd)`): with `TimeoutMs` it calls `modules/toast/toast.js`, which **ignores** `timeoutMs` — the toast fades out after a fixed ~3 s (`toast.css`: `toast-fade-out .3s ease 3s`). Without `TimeoutMs` it calls `modules/common/dialogs/alert.js`, a dialog with a "Got it" button that stays until the user closes it. The dialog code (`modules/dialog/dialog.js`, `dialoghelper.js`) does not pause the player, so video keeps playing behind the box. Other apps may treat both cases differently.
- Info `ServerSwitch` and Status `ServerSwitch` gain `Frequency` and `Display`. Status `SentToday` counts every message sent today (all modes).

### New server setting (0.3.0-beta.14, SettingsSchema 9)

- `SwitchNewServer` (settings page: *New server*, above the message texts) fills `{newServer}`; empty → `the new server`. Example: the owner sets it to `Jellyfin`.
- Default texts are neutral (no server product names). Existing saved texts are not changed.
- Info `ServerSwitch` and Status `ServerSwitch` gain `NewServer` (the rendered value).

## Remove

Delete `CoveHelper.dll` (and any `CoveHelper.dll.new`) from `/mnt/user/appdata/emby/plugins` and restart Emby. Its settings file in `plugins/configurations/` can be deleted too.

## Build

`dotnet build CoveHelper/CoveHelper.csproj -c Release` (netstandard2.0, NuGet `MediaBrowser.Server.Core` 4.9.1.90, compile-time only).
