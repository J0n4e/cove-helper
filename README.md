# Cove Helper (Emby server plugin)

Server-side helper for the Cove app on Emby 4.9 / 4.10. Everything works for **every** Emby client; Cove uses the extras when the plugin is present but never requires it.

Formerly **Pause Keeper** (v0.1–v0.2). All Pause Keeper features are included as the "Pause Keeper" section.

## What it does

- **Pause Keeper** – Emby ends a play session ~60 s after the last ping and reports "playback stopped" while you are merely paused (many clients stop pinging while paused). Cove Helper keeps paused sessions alive (`PlaySessionInfo.Ping` every 20 s, no playback events emitted). After *Max pause minutes* (default 120) it stops the player remotely (optional on-screen message) or lets Emby end the session.
- **Resume Keeper** – when you stop a movie or episode before the library's *min resume percentage* (Library → Advanced, default 5 %), Emby saves position 0 and the item never shows in Continue Watching. Cove Helper writes the stopped position back (only if ≥ *Minimum position*, default 60 s, below 90 % of the runtime, and Emby did not mark it played), so it resumes on every device. Played status is never changed. Log: `CoveHelper: kept resume point …`.
- **Subtitle Watcher** – watches the folders of all video libraries. When a subtitle file (`.srt .ass .ssa .vtt .sub .idx .sup .smi`) is created or renamed next to a video (or in a subfolder of it, e.g. `Subs/`), the video is scanned 10 s later – the same as the item's *Scan for new and updated files* (metadata and images are not replaced), so the subtitle appears without a library scan. Log: `CoveHelper: new subtitle <file>, refreshing <item>`. If the folder watcher can't start (e.g. inotify limit in Docker: `fs.inotify.max_user_watches`), the settings page shows *Subtitle watcher: not available (…)* and everything else keeps working; library folders are re-read every 30 minutes.
- **Automatic updates** – 2 minutes after Emby starts and then every 6 hours it checks the latest GitHub release of this repo. A newer version is installed only if its signature is valid (see below). Emby then shows "restart required"; with *Restart Emby automatically* on, Cove Helper restarts Emby as soon as nobody is playing anything.
- **Info for apps** – `GET /CoveHelper/Info` (any signed-in user) tells Cove the version and capabilities:
  ```json
  {"Name":"Cove Helper","Version":"0.3.0-beta.5","Capabilities":["pauseKeeper","autoUpdate","manage","resumeKeeper","subtitleWatcher"],
   "PauseKeeper":{"Enabled":true,"Running":true,"MaxPauseMinutes":120,"StopPlayerAtMax":true,
                  "SessionsKeptAlive":3,"PlayersStopped":0,"PausedNow":1}}
  ```
  `GET /CoveHelper/Status` (admins) is the full live status used by the settings page; `POST /CoveHelper/Update/Check` (admins) runs an update check now.

## Install (Unraid / Docker, once)

1. **Delete the old `PauseKeeper.dll`** from `/mnt/user/appdata/emby/plugins` (Pause Keeper and Cove Helper must not run together – both would keep sessions alive and stop players).
2. Copy `CoveHelper.dll` (from the [latest release](https://github.com/J0n4e/cove-helper/releases/latest)) to `/mnt/user/appdata/emby/plugins` (`/config/plugins` inside the container).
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

## Beta channel

Releases are either **official** (`vX.Y.Z`, the GitHub "latest" release) or **beta** (`vX.Y.Z-beta.N`, GitHub pre-release, never "latest").

- *Get beta versions* **off** (default): only official releases are installed (`/releases/latest`).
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
  `{"Name","Version","PluginId":"4918235a-c0e2-445d-9b1d-8d8e8b9d472d","SettingsSchema":1,"Capabilities":["pauseKeeper","autoUpdate","manage","resumeKeeper","subtitleWatcher"],"PauseKeeper":{"Enabled","Running","MaxPauseMinutes","StopPlayerAtMax","SessionsKeptAlive","PlayersStopped","PausedNow"},"ResumeKeeper":{"Enabled":bool,"MinResumeSeconds":int,"ResumePointsKept":long},"SubtitleWatcher":{"Enabled":bool,"Running":bool,"Folders":int,"Scans":long}}`
  `resumeKeeper` / `subtitleWatcher` are listed only while their setting is on (0.3.0-beta.5+).
- `GET /CoveHelper/Status` (admin)
  `{"Name","Version","PauseKeeper":{"Running","Enabled","MaxPauseMinutes","StartedUtc","SessionsKeptAlive","TotalPings","LastPingUtc","PlayersStopped","LastStopUtc","StopPlayerAtMax","Paused":[{"User","Device","Client","Item","PausedMinutes","Pings"}]},"ResumeKeeper":{"Enabled","Running","MinResumeSeconds","ResumePointsKept","LastResumeKeptUtc","LastItem","Error"},"SubtitleWatcher":{"Enabled","Running","Folders","Scans","LastSubtitleScan":{"File","Item","Utc"},"Error"},"Update":{"InstalledVersion","LatestSeenVersion","LastCheckUtc","LastResult","PendingVersion","RestartPending","AutoUpdate","AutoRestart","BetaUpdates","Channel":"stable|beta","OnBeta","CanSelfRestart","Checking"}}`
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
| `WatchSubtitles` | bool | `true` |
| `AutoUpdate` | bool | `true` |
| `AutoRestart` | bool | `true` |
| `BetaUpdates` | bool | `false` |

## Remove

Delete `CoveHelper.dll` (and any `CoveHelper.dll.new`) from `/mnt/user/appdata/emby/plugins` and restart Emby. Its settings file in `plugins/configurations/` can be deleted too.

## Build

`dotnet build CoveHelper/CoveHelper.csproj -c Release` (netstandard2.0, NuGet `MediaBrowser.Server.Core` 4.9.1.90, compile-time only).
