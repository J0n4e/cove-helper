using System;
using System.Collections.Generic;
using System.Linq;
using CoveHelper;

// Port of Cove's Tests/InsightsTests.swift (same inputs, same expected numbers) + Cleanup state + Playback Reporting rules.
int fails = 0;
void Check(bool ok, string name) { Console.WriteLine((ok ? "ok   " : "FAIL ") + name); if (!ok) fails++; }

StatsPlay Play(string id, string day, int hour = 20, string item = null, string name = "Movie", string type = "Movie", int seconds = 3600,
               string user = "u1", string userName = "Ann", string device = "Mac") =>
    new StatsPlay { Id = id, Day = day, Time = hour.ToString("00") + ":00", ItemId = item ?? id, Name = name, Type = type, Client = "Cove",
                    Device = device, Method = "DirectPlay", Seconds = seconds, UserId = user, UserName = userName };
StatsPlay Ep(string id, string day, string series = "Show", int n = 1, string user = "u1", string userName = "Ann", int hour = 20, int seconds = 1800) =>
    Play(id, day, hour, null, $"{series} - s1e{n} - Ep {n}", "Episode", seconds, user, userName);
var none = new Dictionary<string, string[]>();

// Busiest weekday / hour (2026-11-01 is a Sunday)
{
    var ps = new List<StatsPlay> { Play("a", "2026-11-01", 21, seconds: 7200), Play("b", "2026-11-02", 9, seconds: 600), Play("c", "2026-11-01", 21, seconds: 600) };
    var w = StatsLogic.WeekdaySeconds(ps);
    Check(w.Length == 7 && w[6] == 7800 && w[0] == 600, "weekday seconds (Mon first)");
    Check(StatsLogic.Busiest(w).Index == 6 && StatsLogic.Busiest(w).Seconds == 7800, "busiest weekday");
    Check(StatsLogic.Busiest(StatsLogic.HourSeconds(ps)).Index == 21, "busiest hour");
    Check(StatsLogic.Busiest(new int[24]) == null, "busiest: all zero → null");
    Check(StatsLogic.Busiest(new[] { 5, 5, 1 }).Index == 0, "busiest ties: earlier");
}
// Binge
{
    var e3b = Ep("3b", "2026-11-03", n: 3); e3b.ItemId = "3";
    var ps = new List<StatsPlay> { Ep("1", "2026-11-03", n: 1), Ep("2", "2026-11-03", n: 2), Ep("3", "2026-11-03", n: 3), e3b,
        Ep("4", "2026-11-04", "Other", 1), Ep("5", "2026-11-04", "Other", 2), Ep("6", "2026-11-03", n: 4, user: "u2", userName: "Bob") };
    var b = StatsLogic.Binge(ps);
    Check(b?.Series == "Show" && b.Episodes == 3 && b.User == "Ann" && b.Day == "2026-11-03", "binge");
    Check(StatsLogic.Binge(new[] { Ep("x", "2026-11-03") }) == null, "one episode isn't a binge");
    Check(StatsLogic.Binge(new[] { Play("m", "2026-11-03") }) == null, "movies aren't binges");
}
// Longest
Check(StatsLogic.Longest(new[] { Play("a", "2026-11-01", seconds: 100), Play("b", "2026-11-02", seconds: 9000), Play("c", "2026-11-03", seconds: 50) })?.Id == "b", "longest session");
Check(StatsLogic.Longest(new StatsPlay[0]) == null, "longest: empty");
// Genres
{
    var ps = new[] { Play("a", "2026-11-01", seconds: 3600), Play("b", "2026-11-01", seconds: 7200), Play("c", "2026-11-01", seconds: 60) };
    var g = new Dictionary<string, string[]> { ["a"] = new[] { "Drama", "Comedy" }, ["b"] = new[] { "Action", "Drama", "Drama" }, ["c"] = new[] { "Horror" } };
    var top = StatsLogic.TopGenres(ps, g);
    Check(string.Join(",", top.Select(t => t.Label)) == "Drama,Action,Comedy,Horror", "top genres order");
    Check(top[0].Seconds == 10800 && top[0].Plays == 2, "top genre seconds/plays");
    Check(StatsLogic.TopGenres(ps, g, 2).Length == 2 && StatsLogic.TopGenres(ps, none).Length == 0, "genre limit / none");
}
// Trend
{
    Check(StatsLogic.Change(12, 10) == 20 && StatsLogic.Change(5, 10) == -50 && StatsLogic.Change(3, 0) == null, "change %");
    Check(StatsLogic.Change(1, 8) == -88 && StatsLogic.Change(3, 8) == -63, "change rounding (away from zero)");
    var t = StatsLogic.Trend(new List<StatsPlay> { Play("a", "2026-11-01"), Ep("e", "2026-11-01") }, new List<StatsPlay> { Play("p", "2026-10-01"), Play("q", "2026-10-02") }, true);
    Check(t.Movies == 1 && t.Episodes == 1 && t.MoviesChange == -50 && t.EpisodesChange == null, "trend");
    Check(StatsLogic.Trend(new List<StatsPlay>(), new List<StatsPlay>(), false).MoviesChange == null, "trend without previous");
}
// New vs rewatch
{
    var s = StatsLogic.NewVsRewatch(new List<StatsPlay> { Play("a", "2026-11-01", item: "m1"), Play("b", "2026-11-01", 10, "m2"), Play("c", "2026-11-02", item: "m2"), Play("d", "2026-11-02", item: "m1", user: "u2") },
                                    new List<StatsPlay> { Play("old", "2026-09-01", item: "m1") });
    Check(s.New == 2 && s.Rewatch == 2, "new vs rewatch");
}
// Popular + quiet
{
    var ps = new List<StatsPlay> { Play("a", "2026-11-01", item: "m1", name: "Dune"), Play("b", "2026-11-01", item: "m1", name: "Dune", user: "u2", userName: "Bob"),
        Play("c", "2026-11-01", item: "m2", name: "Heat"), Play("d", "2026-11-02", item: "m2", name: "Heat"), Play("e", "2026-11-02", item: "m2", name: "Heat") };
    var p = StatsLogic.MostPopular(ps);
    Check(p?.Title == "Dune" && string.Join(",", p.Users) == "Ann,Bob" && p.Plays == 2, "most users beats most plays");
    var sp = StatsLogic.MostPopular(new[] { Ep("1", "2026-11-01", n: 1), Ep("2", "2026-11-01", n: 2, user: "u2", userName: "Bob") });
    Check(sp?.Title == "Show" && sp.Show, "popular show");
    var prev = new List<StatsPlay> { Play("x", "2026-10-01", user: "u3", userName: "Cleo"), Play("y", "2026-10-01") };
    Check(string.Join(",", StatsLogic.QuietUsers(ps, prev)) == "Cleo" && StatsLogic.QuietUsers(ps, new List<StatsPlay>()).Length == 0, "quiet users");
}
// Time to finish
{
    var f = StatsLogic.TimeToFinish(new[] { Play("a", "2026-11-01", item: "m1", seconds: 1800), Play("b", "2026-11-02", item: "m1", seconds: 3600), Play("c", "2026-11-02", item: "m2") });
    Check(f?.Movies == 1 && f.Seconds == 25 * 3600, "time to finish");
    Check(StatsLogic.TimeToFinish(new[] { Play("c", "2026-11-02") }) == null, "time to finish: none");
}
// Periods + data
{
    var today = new DateTime(2026, 11, 22);
    var cur = StatsLogic.LastDays(30, today); var prev = StatsLogic.PreviousDays(30, today);
    Check(cur.Count == 30 && prev.Count == 30 && !cur.Intersect(prev).Any() && string.CompareOrdinal(prev.Last(), cur.First()) < 0, "periods");
    Check(cur.Last() == "2026-11-22" && cur.First() == "2026-10-24" && prev.First() == "2026-09-24", "period bounds");
    var d = StatsLogic.Insights(new List<StatsPlay> { Play("a", "2026-11-01") }, new List<StatsPlay> { Play("b", "2026-10-01", user: "u9", userName: "Zed") }, true,
                                new Dictionary<string, string[]> { ["a"] = new[] { "Drama" } });
    Check(d.Count == 1 && d.Genres[0].Label == "Drama" && string.Join(",", d.Quiet) == "Zed", "insights data");
    Check(StatsLogic.Insights(new List<StatsPlay>(), new List<StatsPlay> { Play("b", "2026-10-01") }, false, none).Quiet.Length == 0, "no quiet without previous");
}
// Year in review
{
    var ps = new List<StatsPlay> { Play("old", "2025-12-31", item: "m0", name: "Old"),
        Play("a", "2026-01-05", 18, "m1", "First", seconds: 7200, device: "TV"), Play("b", "2026-03-10", item: "m1", name: "First", seconds: 3600, device: "TV"),
        Play("c", "2026-03-11", item: "m2", name: "Second", seconds: 1800, device: "Mac"),
        Ep("e1", "2026-03-12", n: 1), Ep("e2", "2026-03-12", n: 2), Ep("e3", "2026-11-20", n: 3, hour: 23) };
    var r = StatsLogic.Review(ps, 2026, new Dictionary<string, string[]> { ["m1"] = new[] { "Sci-Fi" }, ["m2"] = new[] { "Drama" } });
    Check(r.Year == 2026 && r.Movies == 2 && r.Episodes == 3 && r.ActiveDays == 5, "year counts");
    Check(r.Seconds == 7200 + 3600 + 1800 + 3 * 1800, "year seconds");
    Check(r.TopMovies[0].Title == "First" && r.TopShows[0].Title == "Show" && r.TopShows[0].Episodes == 3, "year tops");
    Check(r.TopGenre == "Sci-Fi" && r.BusiestMonth == 2 && r.Binge?.Episodes == 2, "year genre/month/binge");
    Check(r.First?.Id == "a" && r.Last?.Id == "e3" && r.Device == "Mac" && !r.IsEmpty, "year first/last/device");
    Check(StatsLogic.Review(ps, 2024, none).IsEmpty, "empty year");
    var m = StatsLogic.MonthSeconds(new[] { Play("a", "2026-01-02", seconds: 10), Play("b", "2026-12-31", seconds: 20), Play("c", "2026-12-01", seconds: 5) });
    Check(m[0] == 10 && m[11] == 25 && m[5] == 0, "month seconds");
    Check(string.Join(",", StatsLogic.Years(new[] { "2024-05-01", "2025-01-01", "2025-02-01" }, new DateTime(2026, 11, 22))) == "2026,2025,2024", "years");
    Check(string.Join(",", StatsLogic.Years(new string[0], new DateTime(2026, 11, 22))) == "2026", "years: current only");
}
// Episode names
{
    var e = StatsEpisodeName.Parse("Show - s1e2 - Pilot");
    Check(e?.Series == "Show" && e.Season == 1 && e.Number == 2 && e.Title == "Pilot", "episode name");
    Check(StatsEpisodeName.Parse("Show - S10E03")?.Number == 3, "episode name without title");
    Check(StatsEpisodeName.Parse("Just a movie") == null, "not an episode");
}
// Playback Reporting rules
{
    Check(StatsLogic.InGetItemsDay("2026-11-01 23:59:59", "2026-11-01"), "GetItems: 23:59:59 in");
    Check(!StatsLogic.InGetItemsDay("2026-11-01 23:59:59.5000000", "2026-11-01"), "GetItems: 23:59:59.5 out (string compare, as the plugin)");
    Check(StatsLogic.InGetItemsDay("2026-11-01 00:00:00.1", "2026-11-01"), "GetItems: start of day in");
    Check(StatsLogic.PrTime("2026-11-01 21:05:33.1234567") == "21:05", "PR Time from a local timestamp");
    Check(StatsLogic.Filtered(new[] { Play("a", "2026-11-01", seconds: 59), Play("b", "2026-11-01", seconds: 60) }).Count == 1, "plays under 60 s dropped");
}
// Cleanup state + summary (WatchActivity.state / CleanupItem)
{
    CleanupEntryDto E(string n) => new CleanupEntryDto { UserId = n, UserName = n };
    var movieWatched = E("a"); movieWatched.Played = true;
    var movieProg = E("b"); movieProg.PlaybackPositionTicks = 10;
    var movieNone = E("c");
    Check(StatsLogic.State(movieWatched, false) == StatsLogic.Watched && StatsLogic.State(movieProg, false) == StatsLogic.Progress
          && StatsLogic.State(movieNone, false) == StatsLogic.NotStarted, "movie states");
    var sAll = E("a"); sAll.RecursiveItemCount = 10; sAll.UnplayedItemCount = 0;
    var sSome = E("b"); sSome.RecursiveItemCount = 10; sSome.UnplayedItemCount = 6;
    var sNone = E("c"); sNone.RecursiveItemCount = 10; sNone.UnplayedItemCount = 10;
    var sPct = E("d"); sPct.PlayedPercentage = 12;
    Check(StatsLogic.State(sAll, true) == StatsLogic.Watched && StatsLogic.State(sSome, true) == StatsLogic.Progress
          && StatsLogic.State(sNone, true) == StatsLogic.NotStarted && StatsLogic.State(sPct, true) == StatsLogic.Progress, "series states");
    var lp = E("e"); lp.PlayCount = 2; lp.LastPlayedUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    var sum = StatsLogic.Summarize(new List<CleanupEntryDto> { movieWatched, movieProg, movieNone, lp }, 4, false);
    Check(sum.UserCount == 4 && sum.WatchedBy.SequenceEqual(new[] { "a" }) && sum.InProgressBy.SequenceEqual(new[] { "b" }) && sum.PlayCount == 2
          && sum.LastPlayed == lp.LastPlayedUtc && !sum.NeverWatched && Math.Abs(sum.WatchedFraction - 0.25) < 1e-9, "cleanup summary");
    var never = StatsLogic.Summarize(new List<CleanupEntryDto> { E("x") }, 1, false);
    Check(never.NeverWatched && never.WatchedFraction == 0, "never watched");
    Check(StatsLogic.Summarize(new List<CleanupEntryDto>(), 0, true).WatchedFraction == 0, "nobody sees it: fraction 0");
    Check(!StatsLogic.Matters(movieNone, false) && StatsLogic.Matters(lp, false), "only meaningful entries are sent");
}

Console.WriteLine(fails == 0 ? "ALL PASSED" : fails + " FAILED");
return fails == 0 ? 0 : 1;
