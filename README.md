# Pause Keeper (Emby Server plugin)

Stops Emby Server from ending **paused** playback sessions after ~60 seconds
(`PlaySession ... has gone idle while playing` → `Playback stopped reported by app ...`),
which makes notification plugins (e.g. Telegram) send a false "finished playing" and then "is playing" on resume.

References: [emby.media #121614](https://emby.media/community/topic/121614-playback-seemingly-detected-as-constantly-finishing-when-paused),
[emby.media #149425](https://emby.media/community/topic/149425-pausing-for-more-than-60-seconds-kills-the-play-session-%E2%80%94-cannot-resume-without-exiting-the-player).

## How it works

In Emby 4.9/4.10 every `PlaySessionInfo` has a 1-second timer. When its `LastPingTime` is older than
1 minute it logs "has gone idle while playing" and calls `OnPlaybackStopped(IsAutomated=true)`.
Some clients stop pinging while paused.

Pause Keeper listens to `ISessionManager.PlaybackStart/PlaybackProgress/PlaybackStopped`, remembers play
sessions that reported `IsPaused=true`, and every 20 s calls the public SDK method
`PlaySessionInfo.Ping(positionTicks)` for each one that is still present and still paused. This only refreshes
`LastPingTime`; it emits **no** playback events, so other plugins see nothing extra.
Keep-alive stops when the session resumes, stops, disappears, or has been paused longer than `MaxPauseMinutes`.

Settings (Dashboard → Plugins → Pause Keeper): **Enabled** (on), **Max pause minutes** (120, 0 = unlimited),
**Verbose logging** (off). Log lines are prefixed `PauseKeeper:`.

## Install (Unraid / Docker)

1. Download `PauseKeeper.dll` from the latest release.
2. Copy it into the folder mapped to `/config/plugins` in the container, usually
   `/mnt/user/appdata/emby/plugins`.
3. Restart the Emby container.
4. Dashboard → Plugins → Pause Keeper should be listed; open its settings if you want to change anything.

## Test

1. Start any video, pause it, and wait 2+ minutes.
2. Check the server log (Dashboard → Logs, or `/config/logs/embyserver.txt`):
   - expect `PauseKeeper: keeping paused session alive: ...` (one line per pause; more with verbose logging)
   - expect **no** `has gone idle while playing` / `Playback stopped reported by app` for that session
   - no "finished playing" Telegram message until you actually stop.
3. Resume — playback should continue in the same session.

## Remove

Delete `PauseKeeper.dll` (and optionally `PauseKeeper.xml` in `plugins/configurations`) and restart the container.

## Build

```
dotnet build PauseKeeper/PauseKeeper.csproj -c Release
```
Targets `netstandard2.0`, compiles against NuGet `MediaBrowser.Server.Core` 4.9.1.90.
