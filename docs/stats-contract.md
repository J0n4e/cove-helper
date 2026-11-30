# Cove Helper — Library Stats contract (plugin 0.3.0-beta.9)

Server side of Cove's **Activity → Insights**, **Activity → Year in review** and **Activity → Cleanup**.
Source: `CoveHelper/LibraryStats.cs` (job + endpoints), `CoveHelper/LibraryStatsLogic.cs` (pure port of Cove's rules, tested in `tests/StatsTest`).
Cove references are to `J0n4e/cove` branch `Development` (commit read: wStatsRO clone, 2026-11-30).

## Discovery

- `GET /CoveHelper/Info` → `Capabilities` contains `"libraryStats"` **only while the setting is on**; block `"LibraryStats":{"Enabled":bool,"ComputedUtc":string?}`. `SettingsSchema` = **5** (adds config key `LibraryStats`, bool, default `true`).
- `GET /CoveHelper/Status` (admin) → `"LibraryStats":{"Enabled":bool,"Running":bool,"ComputedUtc":string?,"DurationSeconds":double?,"Items":int,"PlaybackReportingAvailable":bool?,"Error":string?}` (`Items` = Cleanup titles).
- Setting off → every `/CoveHelper/Stats/*` route answers **404**; Cove must use its existing path.
- Emby omits null fields: decode everything as optional.

## Common envelope

Every GET answer has:

| Field | Type | Meaning |
|---|---|---|
| `Ready` | bool | `false` until the first run has finished (a run is then queued, at most every 10 min). **Cove: on `Ready:false` fall back to its own loading.** |
| `ComputedUtc` | string (ISO-8601 UTC, `o` format) | when the run that produced the data started |
| `Stale` | bool | data may be outdated: computed on another (server-local) day, older than 26 h, or (Insights/Year) a playback stopped since the run, (Cleanup) library items or user data changed since the run, (limited Year) user data changed. Suggested UI: show the data instantly + a subtle "updated <ComputedUtc>" and an admin "Refresh" (POST Refresh). |

Server "today", days (`yyyy-MM-dd`) and hours are **server local time** (the Emby container's TZ) — the same clock Playback Reporting stores `DateCreated` in.

## Job

Scheduled task `Cove Helper: library statistics` (key `CoveHelperLibraryStats`): daily 03:00, 30 min after the last ItemAdded/ItemRemoved of a Movie/Series/Episode (debounced), 5 min after startup if no result exists, `POST /CoveHelper/Stats/Refresh`, *Compute now* on the settings page. Below-normal thread priority, LongRunning task. Result persisted in `<plugin data>/librarystats.json`.

---

## 1. `GET /CoveHelper/Stats/Insights`

**Auth:** admin only (`[Authenticated(Roles="Admin")]` → 401/403 for others). Cove: Insights needs `stats.availability == .available`, which requires `Policy.IsAdministrator` + Playback Reporting (`StatsService.swift:109-119`, `StatsModels.swift:148-157`).

**Query:** `Range` = `month` | `year` | `all` (optional; omitted → all three). Insights is server-wide in Cove (all users), so there is **no UserId/Year** parameter. Bad Range → 400.

**Response** (`StatsInsightsResponse`):

```jsonc
{
  "Ready": true,
  "ComputedUtc": "2026-11-30T03:00:00.0000000Z",
  "Stale": false,
  "PlaybackReportingAvailable": true,      // false → Ranges empty; Cove shows its "plugin missing" state
  "MaxDataAge": -1,                        // Playback Reporting "Max data age" months (-1 = forever); omitted if unknown
  "Ranges": [
    {
      "Range": "month",                    // "month" | "year" | "all"  (Cove StatsRange .month/.year/.all)
      "Days": 30,                          // 30 | 365 | 1095  (StatsRange.days, StatsModels.swift:52)
      "FirstDay": "2026-11-01", "LastDay": "2026-11-30",
      "Data": {
        "Count": 182,                                    // int: plays in range
        "Weekdays": [3600, 0, 7200, 0, 0, 10800, 5400],  // int[7] seconds, Monday first
        "Hours": [0, 0, /* … 24 ints … */ 0],            // int[24] seconds by start hour
        "BusiestDay":  {"Index": 5, "Seconds": 10800},   // omitted when all 0
        "BusiestHour": {"Index": 21, "Seconds": 25200},
        "Binge": {"Series": "Lost", "User": "Ann", "Day": "2026-11-14", "Episodes": 6, "Seconds": 15840, "ItemId": "12345"},
        "Longest": {                                     // a StatsPlay (see below)
          "Id": "2026-11-20-4711", "Day": "2026-11-20", "Time": "20:05", "ItemId": "998", "Name": "Dune: Part Two",
          "Type": "Movie", "Client": "Cove", "Device": "Mac", "Method": "DirectPlay", "Seconds": 9900,
          "RemoteAddress": "192.168.1.20", "UserId": "4c0ea7608f3a41629a0a43a2f23fbb4c", "UserName": "Ann"
        },
        "Genres": [{"Label": "Drama", "Seconds": 54000, "Plays": 40}],   // ≤ 5
        "Trend": {"Movies": 12, "Episodes": 170, "PrevMovies": 10, "PrevEpisodes": 150, "HasPrevious": true,
                  "MoviesChange": 20, "EpisodesChange": 13},           // *Change omitted when no previous / prev = 0
        "Split": {"New": 150, "Rewatch": 32},
        "Popular": {"Title": "Lost", "ItemId": "12345", "Show": true, "Plays": 40, "Users": ["Ann", "Bob"]},
        "Quiet": ["Cleo"],                                // [] for "all"
        "Finish": {"Seconds": 90000, "Movies": 3}         // omitted when none
      }
    }
  ]
}
```

Field ↔ Cove (all in `Sources/Stats/InsightsModels.swift` unless noted; view `InsightsView.swift:59-116`):

| Field | Cove struct / rule | Card |
|---|---|---|
| `Count` | `InsightsData.count` (`:59`, `:244`) | — |
| `Weekdays`, `BusiestDay` | `weekdaySeconds` `:91`, `busiest` `:105` | "Busiest day" `InsightsView.swift:65-68` |
| `Hours`, `BusiestHour` | `hourSeconds` `:98` | "Busiest hour" `:71-74` |
| `Binge` | `binge` `:111` (≥ 2 distinct episodes) | "Biggest binge" `:77` |
| `Longest` | `longestSession` `:129` | "Longest session" `:81` |
| `Genres` | `topGenres` `:134` (limit 5) | "Favourite genres" `:85-87` |
| `Trend` | `trend` `:156`, `change` `:145` (Swift `.rounded()` = half away from zero) | "Movies · episodes" `:90`, `:116` |
| `Split` | `newVsRewatch` `:163` (`newPercent` computed client-side `:45`) | "New vs rewatched" `:92-95` |
| `Popular` | `mostPopular` `:173` | "Most popular" `:98` |
| `Quiet` | `quietUsers` `:191` | "Quiet users" `:104-106` |
| `Finish` | `timeToFinish` `:200` | "Time to finish" `:108` |
| `MaxDataAge` | `InsightsModel.loadRetention` `InsightsModel.swift:74-83` → `InsightsRetention.hint` `InsightsModels.swift:367` | retention hint `InsightsView.swift:14` |

Cove maps `Data` straight onto `InsightsData` (`StatsPlay.start` = `Day` + `Time` in the Mac calendar, exactly as `StatsDecode.time` `StatsModels.swift:80` builds it from GetItems; `id` = `Id`).

Data definition (= `InsightsModel.loadInsights`, `InsightsModel.swift:43-71`): users = `/Users` (all, incl. disabled), per user the days `PlayActivity` (`StatsService.swift:42`, `days = Insights.lookback` `:238`) marks active (value > 0), the rows of those days as `GetItems` returns them (`StatsService.swift:54-58`), plays < 60 s dropped (`StatsAggregate.filtered`, `StatsModels.swift:190-192`); current = last `Days` days incl. today (`StatsAggregate.days` `StatsModels.swift:195`), previous = the `Days` days before (`Insights.previousDays` `:229`; none for `all`). Genres: item's own `Genres`, else its series' (`loadGenres` `InsightsModel.swift:87-107`).

---

## 2. `GET /CoveHelper/Stats/YearInReview`

**Auth:** any signed-in user. `UserId` (N or dashed GUID, optional, default = caller). Another user's id → **401/403 unless admin**. `Year` (int, optional; default current year if it has data/always present → current year).

**Mode (Cove's rule, `InsightsModel.swift:127-170`, `YearReviewView.swift:36,46`):**
- caller is admin **and** Playback Reporting available → full review from plays (`Limited:false`), `Users` list for the picker, `Years` from PlayActivity over the last 1095 days + current year (`prepareYear` `:131-135`, `YearAggregate.years` `InsightsModels.swift:305`).
- otherwise → **limited** review (`Limited:true`): played movies + episodes from UserData (`fallback` `InsightsModel.swift:173-185`, `InsightsDecode.playedItems` `InsightsModels.swift:397`): `IsPlayed`, `Movie,Episode`, `DatePlayed` desc, max 5000, one play per item at `UserData.LastPlayedDate` with its full runtime, item's own genres. Only items that user can see. `Users` omitted.

**Response** (`StatsYearResponse`):

```jsonc
{
  "Ready": true, "ComputedUtc": "2026-11-30T03:00:00.0000000Z", "Stale": false,
  "PlaybackReportingAvailable": true,
  "Limited": false,
  "MaxDataAge": -1,
  "UserId": "4c0ea7608f3a41629a0a43a2f23fbb4c", "UserName": "Ann",
  "Year": 2026,
  "Years": [2026, 2025, 2024],                       // newest first, always includes the current year
  "Users": [{"Id": "4c0e…", "Name": "Ann", "IsDisabled": false}],   // full mode only (admin picker)
  "Review": {
    "Year": 2026, "Seconds": 1234567, "Movies": 48, "Episodes": 610, "ActiveDays": 201,
    "TopMovies": [{"Id": "998", "Title": "Dune: Part Two", "ItemId": "998", "Seconds": 19800, "Plays": 2}],
    "TopShows":  [{"Id": "Lost", "Title": "Lost", "ItemId": "12345", "Seconds": 360000, "Plays": 120, "Episodes": 110}],
    "TopGenre": "Drama",
    "Months": [36000, 0, 0, 0, 0, 0, 0, 0, 0, 0, 72000, 18000],     // int[12], January first
    "BusiestMonth": 10,                                             // 0 = January, omitted if all 0
    "Binge": {"Series": "Lost", "User": "Ann", "Day": "2026-03-12", "Episodes": 7, "Seconds": 18000, "ItemId": "12360"},
    "First": { /* StatsPlay */ }, "Last": { /* StatsPlay */ },
    "Weekday": 5, "Hour": 21,                                       // 0 = Monday
    "Device": "Living room TV",
    "IsEmpty": false
  }
}
```

Field ↔ Cove `YearReview` (`InsightsModels.swift:263-282`, built by `YearAggregate.review` `:327-342`; view `YearReviewView.swift:113-164`): `Seconds`→`hoursText` "Hours watched", `Movies`/`Episodes` (distinct items), `ActiveDays` "Days with a play", `TopMovies` (`StatsAggregate.topMovies` `StatsModels.swift:221`, limit 5), `TopShows` → `YearShow(top:…, episodes: Episodes)` (`topShows` `:322`), `TopGenre`, `Months`/`BusiestMonth`, `Binge`, `First`/`Last` (sorted by start, then id), `Weekday`/`Hour` (busiest), `Device` (`StatsUsersAggregate.topDevice` `StatsUsersModels.swift:97`: device or client name, most plays then most seconds), `IsEmpty` (= `first == nil`). Year without data → empty review (`IsEmpty:true`, zero arrays).

In limited mode `StatsPlay.Time` / `Day` are the server-local `LastPlayedDate`; `Client`/`Device`/`Method` are `""` (Cove: same, `Device` therefore omitted).

---

## 3. `GET /CoveHelper/Stats/Cleanup`

**Auth:** admin only (Cove: Activity → Cleanup is admin-only, `Cleanup.swift:3`).

**Query:** `LibraryId` (optional, filters to one library), `Type` = `Movie` | `Series` (optional). Normally call without both and filter client-side (Cove's filters/sorts/search stay in Cove: `Cleanup.filtered/sorted/searched`, `Cleanup.swift:296-371`).

**Visibility:** titles in the caller's libraries (children of the user root folder the caller can see) whose CollectionType is none/`movies`/`tvshows`/`mixed`/`homevideos` (`CleanupStore.load` `Cleanup.swift:456`) **and** that the caller can see. `LibraryIds` is cut to those libraries; Cove assigns the first one in its own library order (`Cleanup.swift:475-478`).

**Response** (`StatsCleanupResponse`):

```jsonc
{
  "Ready": true, "ComputedUtc": "2026-11-30T03:00:00.0000000Z", "Stale": false,
  "Users": 6,                                          // enabled users read (Cove "Reading N users")
  "Libraries": [{"Id": "4", "Name": "Movies", "CollectionType": "movies"}],
  "Summary": {"Titles": 2140, "NeverWatched": 611, "SizeBytes": 48120000000000},   // over the returned Items
  "Items": [
    {
      "Id": "998", "Name": "Dune: Part Two", "Type": "Movie",          // "Movie" | "Series"
      "ProductionYear": 2024, "LibraryIds": ["4"],
      "CommunityRating": 8.3, "CriticRating": 92,
      "DateCreated": "2024-05-02T10:11:12.0000000Z",
      "SizeBytes": 61234567890,                                      // movies only: sum of MediaSources[].Size
      "TmdbId": 693134, "ProviderIds": {"Tmdb": "693134", "Imdb": "tt15239678"},
      "PrimaryImageTag": "a1b2c3", "RunTimeTicks": 99600000000, "RecursiveItemCount": 0, "Path": "/movies/Dune Part Two (2024)/…mkv",
      "UserCount": 6,                                                // enabled users who can see it
      "WatchedBy": ["Ann"], "InProgressBy": ["Bob"],
      "PlayCount": 3, "LastPlayedDate": "2026-11-20T21:00:00.0000000Z", "Favourites": 1,
      "NeverWatched": false, "WatchedFraction": 0.16666666666666666,
      "Entries": [                                                   // only users with any state (see below)
        {"UserId": "4c0e…", "UserName": "Ann", "Played": true, "PlayCount": 2, "PlaybackPositionTicks": 0,
         "PlayedPercentage": null, "UnplayedItemCount": null, "RecursiveItemCount": null,
         "LastPlayedDate": "2026-11-20T21:00:00.0000000Z", "IsFavorite": true, "RunTimeTicks": 99600000000}
      ]
    }
  ]
}
```

Field ↔ Cove `CleanupItem` (`Cleanup.swift:14-72`, built in `Cleanup.item` `:263` + `Cleanup.merge` `:285`):

| Field | Cove |
|---|---|
| `Id, Name, Type, ProductionYear, CommunityRating, CriticRating, DateCreated, TmdbId, LibraryIds` | `CleanupItem.id/name/type/year/communityRating/criticRating/dateAdded/tmdbId/libraryId` (`Cleanup.item` `:263-275`) |
| `SizeBytes` | `sizeBytes` (movies only, `:272`) → Size column, Largest/Smallest |
| `PrimaryImageTag, RunTimeTicks, Path, ProviderIds` | for building Cove's `item: Item?` (navigation, poster, Delete…) |
| `Entries` | `entries: [WatchActivityEntry]` (`WatchActivity.entry(item:user:)` `WatchActivity.swift:156`) — decode each to a `WatchActivityEntry` with `WatchActivityUser(id: UserId, name: UserName, disabled: false)` |
| `UserCount, WatchedBy, InProgressBy, PlayCount, LastPlayedDate, Favourites, NeverWatched, WatchedFraction` | the computed vars `userCount/watchedBy/inProgressBy/playCount/lastPlayed/favourites/neverWatched/watchedFraction` (`Cleanup.swift:44-69`), using `WatchActivity.state` (`WatchActivity.swift:65`) |
| `Summary` | `Cleanup.summary` (`:384`) of the unfiltered list ("N titles · M never watched · size", `Glass3DCleanup.swift:115`) — Cove recomputes it for its filtered list anyway |

`Entries` is **compact**: users whose state is "not started" with no play count, no LastPlayedDate and not favourite are left out (they only count in `UserCount`). Cove must therefore use the server's `UserCount` / `WatchedFraction` (or `UserCount` for the denominator) instead of `entries.count`. Users: every **enabled** user (Cove filters disabled ones before reading, `Cleanup.swift:481`), per title via Emby's own DTO code (`IDtoService.GetBaseItemDtos` with `RecursiveItemCount, UserDataPlayCount, UserDataLastPlayedDate`, EnableUserData) = what `/Users/{u}/Items` returns (`Cleanup.userPath` `:244`).

Not included (stay in Cove): `myRating` (your Trakt ★), Nexview `requests`/`requestedAt`, `DeletedItems` filter (`Cleanup.swift:509`) — all client-side data.

---

## 4. `POST /CoveHelper/Stats/Refresh`

Admin. Queues the task; returns the Status block `LibraryStats` (`Running` may still be false for a moment). 404 when the setting is off.

## `StatsPlay` object

`{"Id": string ("yyyy-MM-dd-<rowid>"; limited: "f-<itemId>"), "Day": "yyyy-MM-dd", "Time": "HH:mm", "ItemId": string, "Name": string ("Series - s1e2 - Title" for episodes), "Type": "Movie"|"Episode"|…, "Client", "Device", "Method", "Seconds": int, "RemoteAddress", "UserId": N-guid, "UserName"}` — the fields of Cove's `StatsPlay` (`StatsModels.swift:8-32`).

## Permission summary

| Endpoint | Who | Data |
|---|---|---|
| Insights | admins | server-wide (all users' plays) |
| YearInReview | everyone: self; admins: anyone | admin + Playback Reporting → plays; else limited (user's own played items, only items that user can see) |
| Cleanup | admins | titles the calling admin can see, every enabled user's state |
| Refresh | admins | — |

## Where the server can differ from Cove (by design or unavoidable)

1. **Time zone / "today"**: Cove builds day windows from the Mac's today and the Mac calendar; the server uses server-local today. Playback Reporting rows carry server-local day/time in both, so plays/hours/weekdays are identical; only the window edge differs if Mac and server are in different time zones or around midnight. Limited Year in review: Cove derives day/hour from `LastPlayedDate` in the Mac's zone, the server in its own.
2. **Freshness**: precomputed (03:00 + 30 min after library changes). Plays since the last run are missing → `Stale:true`; Cove re-fetches *today* every time.
3. **Genres**: Cove looks up genres for at most 1500 most-recent played items per load (`InsightsModel.genreLimit`, `:31`) and caches across loads; the server looks up all → for very large ranges (`all`) the server's Top genres can be more complete than Cove's.
4. **Genre visibility**: Cove looks up genres as the signed-in admin (`/Users/{admin}/Items?Ids=`), the server without user filter (only differs for items the admin can't see).
5. **Ties**: where Cove's result depends on Swift Dictionary iteration order (e.g. two users binge the same series the same day with the same count; identical-minute starts), the server picks deterministically (by user id/title ordinal).
6. **String order**: Cove's `localizedCaseInsensitiveCompare` (user lists in Popular/Quiet) is approximated with ordinal-ignore-case.
7. **Cleanup libraries**: Cove uses `/Users/{me}/Views`; the server uses the caller's collection folders. Differs only with Emby's grouped views (e.g. "group movies into collections"/merged views).
8. **Not reproducible at all**: personal ★ ratings (Trakt, on the Mac), Nexview requests, Cove's local "deleted items" list, `Item` decoding (Cove builds it from the returned fields).
