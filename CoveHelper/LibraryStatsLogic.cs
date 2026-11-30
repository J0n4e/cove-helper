using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

// Library Stats: pure rules (no Emby types) so tests/StatsTest can run them. A line-by-line port of Cove's
// Sources/Stats/InsightsModels.swift (Insights, YearAggregate), StatsModels.swift (StatsAggregate, StatsEpisodeName),
// StatsUsersModels.swift (topDevice) and Shared/WatchActivity.swift + Shared/Cleanup.swift (watch state, summary),
// so the server's numbers are Cove's numbers. Keep in sync with those files.
namespace CoveHelper
{
    /// <summary>One play as Playback Reporting's GetItems returns it (a PlaybackActivity row), tagged with its user.</summary>
    public class StatsPlay
    {
        public string Id { get; set; }          // "yyyy-MM-dd-rowid" (Cove's StatsPlay.id)
        public string Day { get; set; }         // yyyy-MM-dd
        public string Time { get; set; }        // HH:mm (server local)
        public string ItemId { get; set; }
        public string Name { get; set; }
        public string Type { get; set; }
        public string Client { get; set; }
        public string Device { get; set; }
        public string Method { get; set; }
        public int Seconds { get; set; }
        public string RemoteAddress { get; set; }
        public string UserId { get; set; }
        public string UserName { get; set; }
        /// <summary>Exact start (limited plays from UserData.LastPlayedDate); null = Day + Time.</summary>
        internal DateTime? ExactStart;

        internal bool IsMovie => string.Equals(Type, "movie", StringComparison.OrdinalIgnoreCase);
        internal bool IsEpisode => string.Equals(Type, "episode", StringComparison.OrdinalIgnoreCase);
        internal StatsEpisodeName Episode => IsEpisode ? StatsEpisodeName.Parse(Name) : null;
        internal string DisplayTitle => Episode?.Series ?? Name;

        private DateTime? _start;
        private bool _startDone;
        /// <summary>Cove: day + HH:mm on that day; midnight when the time is unreadable; null when the day is.</summary>
        internal DateTime? Start
        {
            get
            {
                if (_startDone) return _start;
                _startDone = true;
                if (ExactStart.HasValue) return _start = ExactStart;
                if (!StatsLogic.TryDay(Day, out var d)) return _start = null;
                var parts = (Time ?? "").Trim().Split(':');
                if (parts.Length >= 2 && int.TryParse(parts[0], out var h) && int.TryParse(parts[1], out var m))
                    return _start = d.AddHours(Math.Min(h, 23)).AddMinutes(Math.Min(m, 59));
                return _start = d;
            }
        }
        internal DateTime StartOrMin => Start ?? DateTime.MinValue;
    }

    public class StatsEpisodeName
    {
        public string Series, Title;
        public int Season, Number;
        private static readonly Regex Rx = new Regex(@" - s(\d+)e(\d+)( - |$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static StatsEpisodeName Parse(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            var m = Rx.Match(s);
            if (!m.Success) return null;
            var series = s.Substring(0, m.Index);
            if (series.Length == 0) return null;
            if (!int.TryParse(m.Groups[1].Value, out var season) || !int.TryParse(m.Groups[2].Value, out var num)) return null;
            return new StatsEpisodeName { Series = series, Season = season, Number = num, Title = s.Substring(m.Index + m.Length) };
        }
    }

    // ---------- result shapes (also the JSON the API returns) ----------

    public class StatsSlotDto { public int Index { get; set; } public int Seconds { get; set; } }
    public class StatsCountDto { public string Label { get; set; } public int Seconds { get; set; } public int Plays { get; set; } }
    public class StatsBingeDto
    {
        public string Series { get; set; }
        public string User { get; set; }
        public string Day { get; set; }
        public int Episodes { get; set; }
        public int Seconds { get; set; }
        public string ItemId { get; set; }
    }
    public class StatsTrendDto
    {
        public int Movies { get; set; }
        public int Episodes { get; set; }
        public int PrevMovies { get; set; }
        public int PrevEpisodes { get; set; }
        public bool HasPrevious { get; set; }
        public int? MoviesChange { get; set; }
        public int? EpisodesChange { get; set; }
    }
    public class StatsSplitDto { public int New { get; set; } public int Rewatch { get; set; } }
    public class StatsPopularDto
    {
        public string Title { get; set; }
        public string ItemId { get; set; }
        public bool Show { get; set; }
        public int Plays { get; set; }
        public string[] Users { get; set; }
    }
    public class StatsFinishDto { public int Seconds { get; set; } public int Movies { get; set; } }

    public class InsightsDataDto
    {
        public int Count { get; set; }
        public int[] Weekdays { get; set; }
        public int[] Hours { get; set; }
        public StatsSlotDto BusiestDay { get; set; }
        public StatsSlotDto BusiestHour { get; set; }
        public StatsBingeDto Binge { get; set; }
        public StatsPlay Longest { get; set; }
        public StatsCountDto[] Genres { get; set; }
        public StatsTrendDto Trend { get; set; }
        public StatsSplitDto Split { get; set; }
        public StatsPopularDto Popular { get; set; }
        public string[] Quiet { get; set; }
        public StatsFinishDto Finish { get; set; }
    }

    public class StatsTopDto
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string ItemId { get; set; }
        public int Seconds { get; set; }
        public int Plays { get; set; }
        public int? Episodes { get; set; }   // top shows only: distinct episodes played
    }

    public class YearReviewDto
    {
        public int Year { get; set; }
        public int Seconds { get; set; }
        public int Movies { get; set; }
        public int Episodes { get; set; }
        public int ActiveDays { get; set; }
        public StatsTopDto[] TopMovies { get; set; }
        public StatsTopDto[] TopShows { get; set; }
        public string TopGenre { get; set; }
        public int[] Months { get; set; }
        public int? BusiestMonth { get; set; }
        public StatsBingeDto Binge { get; set; }
        public StatsPlay First { get; set; }
        public StatsPlay Last { get; set; }
        public int? Weekday { get; set; }
        public int? Hour { get; set; }
        public string Device { get; set; }
        public bool IsEmpty { get; set; }
    }

    /// <summary>One user's state for a Cleanup title (Cove's WatchActivityEntry).</summary>
    public class CleanupEntryDto
    {
        public string UserId { get; set; }
        public string UserName { get; set; }
        public bool Played { get; set; }
        public int PlayCount { get; set; }
        public long PlaybackPositionTicks { get; set; }
        public double? PlayedPercentage { get; set; }
        public int? UnplayedItemCount { get; set; }
        public int? RecursiveItemCount { get; set; }
        public string LastPlayedDate { get; set; }
        public bool IsFavorite { get; set; }
        public long? RunTimeTicks { get; set; }
        internal DateTime? LastPlayedUtc;
    }

    public static class StatsLogic
    {
        public const int MinSeconds = 60;
        public static readonly int[] RangeDays = { 7, 30, 365, 1095 };   // week, month, year, all (StatsRange.days)

        public static bool TryDay(string day, out DateTime d) =>
            DateTime.TryParseExact(day ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d);
        public static string DayString(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        /// <summary>Swift Comparable String: unicode-scalar order (ordinal for our purposes).</summary>
        internal static int Cmp(string a, string b) => string.CompareOrdinal(a ?? "", b ?? "");
        /// <summary>localizedCaseInsensitiveCompare, approximated invariantly.</summary>
        internal static int CmpCI(string a, string b)
        {
            var r = string.Compare(a ?? "", b ?? "", StringComparison.OrdinalIgnoreCase);
            return r != 0 ? r : string.CompareOrdinal(a ?? "", b ?? "");
        }
        /// <summary>Swift .rounded(): to nearest, halves away from zero.</summary>
        internal static int Round(double v) => (int)Math.Round(v, MidpointRounding.AwayFromZero);

        /// <summary>Swift max(by:): the FIRST maximal element (later equal ones don't replace it).</summary>
        internal static T MaxBy<T>(IEnumerable<T> xs, Func<T, T, bool> less) where T : class
        {
            T best = null;
            foreach (var x in xs) if (best == null || less(best, x)) best = x;
            return best;
        }

        public static int TotalSeconds(IEnumerable<StatsPlay> ps) => ps.Sum(p => p.Seconds);
        public static List<StatsPlay> Filtered(IEnumerable<StatsPlay> ps) => ps.Where(p => p.Seconds >= MinSeconds).ToList();
        private static IEnumerable<StatsPlay> Known(IEnumerable<StatsPlay> ps) => ps.Where(p => p.Start.HasValue);
        private static int Weekday(DateTime d) => ((int)d.DayOfWeek + 6) % 7;   // Monday = 0

        /// <summary>The `n` days ending `today`, oldest first.</summary>
        public static List<string> LastDays(int n, DateTime today) =>
            Enumerable.Range(0, n).Reverse().Select(i => DayString(today.Date.AddDays(-i))).ToList();
        /// <summary>The `n` days right before the last `n` (Insights.previousDays).</summary>
        public static List<string> PreviousDays(int n, DateTime today) =>
            Enumerable.Range(n, n).Reverse().Select(i => DayString(today.Date.AddDays(-i))).ToList();

        public static string TitleKey(StatsPlay p) => p.IsEpisode ? "s:" + p.DisplayTitle : "i:" + p.ItemId;

        public static int[] WeekdaySeconds(IEnumerable<StatsPlay> ps)
        {
            var o = new int[7];
            foreach (var p in Known(ps)) o[Weekday(p.Start.Value)] += p.Seconds;
            return o;
        }

        public static int[] HourSeconds(IEnumerable<StatsPlay> ps)
        {
            var o = new int[24];
            foreach (var p in Known(ps)) o[p.Start.Value.Hour] += p.Seconds;
            return o;
        }

        public static StatsSlotDto Busiest(int[] v)
        {
            if (v.Length == 0) return null;
            var m = v.Max();
            if (m <= 0) return null;
            return new StatsSlotDto { Index = Array.IndexOf(v, m), Seconds = m };
        }

        public static StatsBingeDto Binge(IEnumerable<StatsPlay> plays)
        {
            var rows = plays.Where(p => p.IsEpisode).GroupBy(p => p.UserId + "|" + p.Day + "|" + p.DisplayTitle).Select(g =>
            {
                var ps = g.ToList();
                return new StatsBingeDto
                {
                    Series = ps[0].DisplayTitle, User = ps[0].UserName, Day = ps[0].Day,
                    Episodes = ps.Select(p => p.ItemId).Distinct().Count(), Seconds = TotalSeconds(ps),
                    ItemId = (MaxBy(ps, (a, b) => a.StartOrMin < b.StartOrMin) ?? ps[0]).ItemId
                };
            }).OrderBy(b => b.User, StringComparer.Ordinal);   // determinism where Cove's dictionary order decides
            var best = MaxBy(rows, (a, b) =>
            {
                if (a.Episodes != b.Episodes) return a.Episodes < b.Episodes;
                if (a.Day != b.Day) return Cmp(a.Day, b.Day) < 0;
                return Cmp(a.Series, b.Series) > 0;
            });
            return best != null && best.Episodes >= 2 ? best : null;
        }

        public static StatsPlay Longest(IEnumerable<StatsPlay> ps) =>
            MaxBy(ps, (a, b) => a.Seconds != b.Seconds ? a.Seconds < b.Seconds : a.StartOrMin < b.StartOrMin);

        public static StatsCountDto[] TopGenres(IEnumerable<StatsPlay> plays, IDictionary<string, string[]> genres, int limit = 5)
        {
            var s = new Dictionary<string, int>(); var n = new Dictionary<string, int>();
            foreach (var p in plays)
            {
                if (p.ItemId == null || !genres.TryGetValue(p.ItemId, out var gs) || gs == null) continue;
                foreach (var g in new HashSet<string>(gs))
                {
                    if (string.IsNullOrEmpty(g)) continue;
                    s[g] = (s.TryGetValue(g, out var a) ? a : 0) + p.Seconds;
                    n[g] = (n.TryGetValue(g, out var b) ? b : 0) + 1;
                }
            }
            return s.Select(kv => new StatsCountDto { Label = kv.Key, Seconds = kv.Value, Plays = n[kv.Key] })
                .OrderByDescending(c => c.Seconds).ThenBy(c => c.Label, StringComparer.Ordinal).Take(limit).ToArray();
        }

        public static int? Change(int current, int previous) =>
            previous > 0 ? Round((double)(current - previous) / previous * 100) : (int?)null;

        public static StatsTrendDto Trend(List<StatsPlay> cur, List<StatsPlay> prev, bool hasPrevious)
        {
            var t = new StatsTrendDto
            {
                Movies = cur.Count(p => p.IsMovie), Episodes = cur.Count(p => p.IsEpisode),
                PrevMovies = prev.Count(p => p.IsMovie), PrevEpisodes = prev.Count(p => p.IsEpisode), HasPrevious = hasPrevious
            };
            t.MoviesChange = hasPrevious ? Change(t.Movies, t.PrevMovies) : null;
            t.EpisodesChange = hasPrevious ? Change(t.Episodes, t.PrevEpisodes) : null;
            return t;
        }

        public static StatsSplitDto NewVsRewatch(List<StatsPlay> plays, List<StatsPlay> earlier)
        {
            var seen = new HashSet<string>(earlier.Select(p => p.UserId + "|" + p.ItemId));
            int fresh = 0, again = 0;
            foreach (var p in plays.OrderBy(p => p.StartOrMin).ThenBy(p => p.Id, StringComparer.Ordinal))
                if (seen.Add(p.UserId + "|" + p.ItemId)) fresh++; else again++;
            return new StatsSplitDto { New = fresh, Rewatch = again };
        }

        public static StatsPopularDto MostPopular(IEnumerable<StatsPlay> plays)
        {
            var rows = plays.Where(p => p.IsMovie || p.IsEpisode).GroupBy(TitleKey).Select(g =>
            {
                var ps = g.ToList();
                var latest = MaxBy(ps, (a, b) => a.StartOrMin < b.StartOrMin) ?? ps[0];
                var users = new HashSet<string>(ps.Select(p => string.IsNullOrEmpty(p.UserName) ? p.UserId : p.UserName).Where(u => !string.IsNullOrEmpty(u)))
                    .OrderBy(u => u, Comparer<string>.Create(CmpCI)).ToArray();
                return Tuple.Create(new StatsPopularDto { Title = latest.DisplayTitle, ItemId = latest.ItemId, Show = latest.IsEpisode, Plays = ps.Count, Users = users }, TotalSeconds(ps));
            }).OrderBy(r => r.Item1.Title, StringComparer.Ordinal);
            return MaxBy(rows, (a, b) =>
            {
                if (a.Item1.Users.Length != b.Item1.Users.Length) return a.Item1.Users.Length < b.Item1.Users.Length;
                if (a.Item1.Plays != b.Item1.Plays) return a.Item1.Plays < b.Item1.Plays;
                if (a.Item2 != b.Item2) return a.Item2 < b.Item2;
                return Cmp(a.Item1.Title, b.Item1.Title) > 0;
            })?.Item1;
        }

        public static string[] QuietUsers(List<StatsPlay> current, List<StatsPlay> previous)
        {
            var now = new HashSet<string>(current.Select(p => p.UserId));
            var names = new Dictionary<string, string>();
            foreach (var p in previous) if (!now.Contains(p.UserId)) names[p.UserId ?? ""] = string.IsNullOrEmpty(p.UserName) ? p.UserId : p.UserName;
            return names.Values.OrderBy(v => v, Comparer<string>.Create(CmpCI)).ToArray();
        }

        public static StatsFinishDto TimeToFinish(IEnumerable<StatsPlay> plays)
        {
            var spans = Known(plays).Where(p => p.IsMovie).GroupBy(p => p.UserId + "|" + p.ItemId).Where(g => g.Count() >= 2).Select(g =>
            {
                var s = g.OrderBy(p => p.Start.Value).ToList();
                var last = s[s.Count - 1];
                return (last.Start.Value.AddSeconds(last.Seconds) - s[0].Start.Value).TotalSeconds;
            }).ToList();
            if (spans.Count == 0) return null;
            return new StatsFinishDto { Seconds = Round(spans.Sum() / spans.Count), Movies = spans.Count };
        }

        public static InsightsDataDto Insights(List<StatsPlay> current, List<StatsPlay> previous, bool hasPrevious, IDictionary<string, string[]> genres)
        {
            var w = WeekdaySeconds(current); var h = HourSeconds(current);
            return new InsightsDataDto
            {
                Count = current.Count, Weekdays = w, Hours = h, BusiestDay = Busiest(w), BusiestHour = Busiest(h),
                Binge = Binge(current), Longest = Longest(current), Genres = TopGenres(current, genres),
                Trend = Trend(current, previous, hasPrevious), Split = NewVsRewatch(current, previous), Popular = MostPopular(current),
                Quiet = hasPrevious ? QuietUsers(current, previous) : new string[0], Finish = TimeToFinish(current)
            };
        }

        // ---------- Year in review ----------

        public static string TopDevice(IEnumerable<StatsPlay> plays)
        {
            var g = plays.Select(p => new { Name = string.IsNullOrEmpty(p.Device) ? p.Client : p.Device, S = p.Seconds })
                .Where(x => !string.IsNullOrEmpty(x.Name)).GroupBy(x => x.Name)
                .Select(x => Tuple.Create(x.Key, x.Count(), x.Sum(y => y.S))).OrderBy(x => x.Item1, StringComparer.Ordinal);
            return MaxBy(g, (a, b) =>
            {
                if (a.Item2 != b.Item2) return a.Item2 < b.Item2;
                if (a.Item3 != b.Item3) return a.Item3 < b.Item3;
                return Cmp(a.Item1, b.Item1) > 0;
            })?.Item1;
        }

        private static IEnumerable<StatsTopDto> TopSorted(IEnumerable<StatsTopDto> xs) =>
            xs.OrderByDescending(t => t.Seconds).ThenBy(t => t.Title, StringComparer.Ordinal);

        public static StatsTopDto[] TopMovies(List<StatsPlay> plays, int limit = 5) =>
            TopSorted(plays.Where(p => p.IsMovie).GroupBy(p => p.ItemId).Select(g =>
            {
                var ps = g.ToList();
                return new StatsTopDto { Id = g.Key, Title = ps[0].Name, ItemId = g.Key, Seconds = TotalSeconds(ps), Plays = ps.Count };
            })).Take(limit).ToArray();

        public static StatsTopDto[] TopShows(List<StatsPlay> plays, int limit = 5) =>
            TopSorted(plays.Where(p => p.IsEpisode).GroupBy(p => p.DisplayTitle).Select(g =>
            {
                var ps = g.ToList();
                var latest = MaxBy(ps, (a, b) => a.StartOrMin < b.StartOrMin) ?? ps[0];
                return new StatsTopDto { Id = g.Key, Title = g.Key, ItemId = latest.ItemId, Seconds = TotalSeconds(ps), Plays = ps.Count,
                                         Episodes = ps.Select(p => p.ItemId).Distinct().Count() };
            })).Take(limit).ToArray();

        public static int[] MonthSeconds(IEnumerable<StatsPlay> plays)
        {
            var o = new int[12];
            foreach (var p in plays)
            {
                var parts = (p.Day ?? "").Split('-');
                if (parts.Length >= 2 && int.TryParse(parts[1], out var m) && m >= 1 && m <= 12) o[m - 1] += p.Seconds;
            }
            return o;
        }

        /// <summary>Years with data (newest first), always with the current one.</summary>
        public static int[] Years(IEnumerable<string> days, DateTime today)
        {
            var set = new HashSet<int>();
            foreach (var d in days) if (d != null && d.Length >= 4 && int.TryParse(d.Substring(0, 4), out var y)) set.Add(y);
            set.Add(today.Year);
            return set.OrderByDescending(y => y).ToArray();
        }

        public static YearReviewDto Review(IEnumerable<StatsPlay> all, int year, IDictionary<string, string[]> genres)
        {
            var prefix = year.ToString("0000", CultureInfo.InvariantCulture) + "-";
            var ps = all.Where(p => (p.Day ?? "").StartsWith(prefix, StringComparison.Ordinal)).ToList();
            var sorted = ps.OrderBy(p => p.StartOrMin).ThenBy(p => p.Id, StringComparer.Ordinal).ToList();
            var months = MonthSeconds(ps);
            return new YearReviewDto
            {
                Year = year, Seconds = TotalSeconds(ps),
                Movies = ps.Where(p => p.IsMovie).Select(p => p.ItemId).Distinct().Count(),
                Episodes = ps.Where(p => p.IsEpisode).Select(p => p.ItemId).Distinct().Count(),
                ActiveDays = ps.Select(p => p.Day).Distinct().Count(),
                TopMovies = TopMovies(ps), TopShows = TopShows(ps),
                TopGenre = TopGenres(ps, genres, 1).FirstOrDefault()?.Label,
                Months = months, BusiestMonth = Busiest(months)?.Index, Binge = Binge(ps),
                First = sorted.FirstOrDefault(), Last = sorted.LastOrDefault(),
                Weekday = Busiest(WeekdaySeconds(ps))?.Index, Hour = Busiest(HourSeconds(ps))?.Index,
                Device = TopDevice(ps), IsEmpty = sorted.Count == 0
            };
        }

        // ---------- Cleanup (WatchActivity.state + CleanupItem summary) ----------

        public const int Watched = 0, Progress = 1, NotStarted = 2;

        public static int State(CleanupEntryDto e, bool folder)
        {
            if (folder)
            {
                if (e.Played) return Watched;
                if (e.RecursiveItemCount.HasValue && e.RecursiveItemCount.Value > 0 && e.UnplayedItemCount.HasValue)
                {
                    var r = e.RecursiveItemCount.Value; var u = e.UnplayedItemCount.Value;
                    if (u == 0) return Watched;
                    double f = (e.PlayedPercentage.HasValue && e.PlayedPercentage.Value / 100 > 0) ? e.PlayedPercentage.Value / 100 : 1 - (double)u / r;
                    return f > 0 ? Progress : NotStarted;
                }
                if (e.PlayedPercentage.HasValue && e.PlayedPercentage.Value > 0) return Progress;
                return NotStarted;
            }
            if (e.Played) return Watched;
            return e.PlaybackPositionTicks > 0 ? Progress : NotStarted;
        }

        /// <summary>Whether the entry changes anything beyond 'one more user who can see it'.</summary>
        public static bool Matters(CleanupEntryDto e, bool folder) =>
            State(e, folder) != NotStarted || e.PlayCount > 0 || e.LastPlayedUtc.HasValue || e.IsFavorite;

        public class CleanupSummary
        {
            public int UserCount, PlayCount, Favourites;
            public string[] WatchedBy, InProgressBy;
            public DateTime? LastPlayed;
            public bool NeverWatched;
            public double WatchedFraction;
        }

        /// <summary>`entries`: enabled users who can see the title (Cove filters disabled users before reading).</summary>
        public static CleanupSummary Summarize(IList<CleanupEntryDto> entries, int userCount, bool folder)
        {
            var s = new CleanupSummary
            {
                UserCount = userCount,
                WatchedBy = entries.Where(e => State(e, folder) == Watched).Select(e => e.UserName).ToArray(),
                InProgressBy = entries.Where(e => State(e, folder) == Progress).Select(e => e.UserName).ToArray(),
                PlayCount = entries.Sum(e => e.PlayCount),
                Favourites = entries.Count(e => e.IsFavorite),
                LastPlayed = entries.Where(e => e.LastPlayedUtc.HasValue).Select(e => e.LastPlayedUtc).DefaultIfEmpty(null).Max()
            };
            s.NeverWatched = s.WatchedBy.Length == 0 && s.InProgressBy.Length == 0 && s.PlayCount == 0 && !s.LastPlayed.HasValue;
            s.WatchedFraction = userCount == 0 ? 0 : (double)s.WatchedBy.Length / userCount;
            return s;
        }

        // ---------- Playback Reporting rows ----------

        private static readonly string[] PrFormats =
        {
            "THHmmssK", "THHmmK", "HH:mm:ss.FFFFFFFK", "HH:mm:ssK", "HH:mmK", "yyyy-MM-dd HH:mm:ss.FFFFFFFK", "yyyy-MM-dd HH:mm:ssK",
            "yyyy-MM-dd HH:mmK", "yyyy-MM-ddTHH:mm:ss.FFFFFFFK", "yyyy-MM-ddTHH:mmK", "yyyy-MM-ddTHH:mm:ssK", "yyyyMMddHHmmssK",
            "yyyyMMddHHmmK", "yyyyMMddTHHmmssFFFFFFFK", "THHmmss", "THHmm", "HH:mm:ss.FFFFFFF", "HH:mm:ss", "HH:mm",
            "yyyy-MM-dd HH:mm:ss.FFFFFFF", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-ddTHH:mm:ss.FFFFFFF", "yyyy-MM-ddTHH:mm",
            "yyyy-MM-ddTHH:mm:ss", "yyyyMMddHHmmss", "yyyyMMddHHmm", "yyyyMMddTHHmmssFFFFFFF", "yyyy-MM-dd", "yyyyMMdd", "yy-MM-dd"
        };

        /// <summary>Playback Reporting's "Time": ReadDateTime(DateCreated).ToLocalTime().ToString("HH:mm").</summary>
        public static string PrTime(string dateCreated)
        {
            try
            {
                return DateTime.ParseExact(dateCreated, PrFormats, DateTimeFormatInfo.InvariantInfo, DateTimeStyles.None)
                    .ToUniversalTime().ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
            }
            catch { return ""; }
        }

        /// <summary>GetItems(day) takes rows with day+" 00:00:00" &lt;= DateCreated &lt;= day+" 23:59:59" (string compare).</summary>
        public static bool InGetItemsDay(string dateCreated, string day) =>
            string.CompareOrdinal(dateCreated, day + " 00:00:00") >= 0 && string.CompareOrdinal(dateCreated, day + " 23:59:59") <= 0;
    }
}
