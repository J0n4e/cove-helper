using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Querying;
using MediaBrowser.Model.Serialization;
using MediaBrowser.Model.Tasks;
using CoveHelper.Configuration;

namespace CoveHelper
{
    // ---------- stored + served shapes ----------

    public class LibraryStatsStatusDto
    {
        public bool Enabled { get; set; }
        public bool Running { get; set; }
        public string ComputedUtc { get; set; }
        public double? DurationSeconds { get; set; }
        public int Items { get; set; }
        public bool? PlaybackReportingAvailable { get; set; }
        public string Error { get; set; }
    }

    public class LibraryStatsInfoDto
    {
        public bool Enabled { get; set; }
        public string ComputedUtc { get; set; }
    }

    public class StatsUserDto
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public bool IsDisabled { get; set; }
    }

    public class InsightsRangeDto
    {
        public string Range { get; set; }          // "month" | "year" | "all" (Cove StatsRange .month/.year/.all)
        public int Days { get; set; }              // 30 | 365 | 1095
        public string FirstDay { get; set; }       // first day of the range (server local)
        public string LastDay { get; set; }        // today when computed
        public InsightsDataDto Data { get; set; }
    }

    public class StoredYear
    {
        public string UserId { get; set; }
        public bool Limited { get; set; }
        public int[] Years { get; set; }
        public YearReviewDto[] Reviews { get; set; }
    }

    public class CleanupLibraryDto
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string CollectionType { get; set; }
    }

    public class CleanupItemDto
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Type { get; set; }
        public int? ProductionYear { get; set; }
        public string[] LibraryIds { get; set; }
        public double? CommunityRating { get; set; }
        public double? CriticRating { get; set; }
        public string DateCreated { get; set; }
        public long? SizeBytes { get; set; }
        public int? TmdbId { get; set; }
        public Dictionary<string, string> ProviderIds { get; set; }
        public string PrimaryImageTag { get; set; }
        public long? RunTimeTicks { get; set; }
        public int? RecursiveItemCount { get; set; }
        public string Path { get; set; }
        public int UserCount { get; set; }
        public string[] WatchedBy { get; set; }
        public string[] InProgressBy { get; set; }
        public int PlayCount { get; set; }
        public string LastPlayedDate { get; set; }
        public int Favourites { get; set; }
        public bool NeverWatched { get; set; }
        public double WatchedFraction { get; set; }
        public CleanupEntryDto[] Entries { get; set; }
        /// <summary>Store only (stripped from answers): enabled users (N-format ids) who can see the title.</summary>
        public string[] VisibleTo { get; set; }
    }

    public class StatsStore
    {
        public int Version { get; set; } = 1;
        public string ComputedUtc { get; set; }
        public string ComputedDay { get; set; }
        public double DurationSeconds { get; set; }
        public bool PlaybackReportingAvailable { get; set; }
        public string PlaybackReportingError { get; set; }
        public int? MaxDataAge { get; set; }
        public int Plays { get; set; }
        public StatsUserDto[] Users { get; set; }
        public InsightsRangeDto[] Insights { get; set; }
        public StoredYear[] Years { get; set; }
        public StoredYear[] LimitedYears { get; set; }
        public CleanupLibraryDto[] Libraries { get; set; }
        public CleanupItemDto[] Cleanup { get; set; }
        public int CleanupUsers { get; set; }
    }

    public class StatsInsightsResponse
    {
        public bool Ready { get; set; }
        public string ComputedUtc { get; set; }
        public bool Stale { get; set; }
        public bool PlaybackReportingAvailable { get; set; }
        public int? MaxDataAge { get; set; }
        public InsightsRangeDto[] Ranges { get; set; }
    }

    public class StatsYearResponse
    {
        public bool Ready { get; set; }
        public string ComputedUtc { get; set; }
        public bool Stale { get; set; }
        public bool PlaybackReportingAvailable { get; set; }
        public bool Limited { get; set; }
        public int? MaxDataAge { get; set; }
        public string UserId { get; set; }
        public string UserName { get; set; }
        public int Year { get; set; }
        public int[] Years { get; set; }
        public StatsUserDto[] Users { get; set; }
        public YearReviewDto Review { get; set; }
    }

    public class CleanupSummaryDto
    {
        public int Titles { get; set; }
        public int NeverWatched { get; set; }
        public long? SizeBytes { get; set; }
    }

    public class StatsCleanupResponse
    {
        public bool Ready { get; set; }
        public string ComputedUtc { get; set; }
        public bool Stale { get; set; }
        public int Users { get; set; }
        public CleanupLibraryDto[] Libraries { get; set; }
        public CleanupItemDto[] Items { get; set; }
        public CleanupSummaryDto Summary { get; set; }
    }

    public class StatsException : Exception
    {
        public int Status;
        public StatsException(int status, string message) : base(message) { Status = status; }
    }

    /// <summary>
    /// Library Stats: pre-computes what Cove's Activity → Insights, Year in review and Cleanup compute on the Mac
    /// (same definitions, LibraryStatsLogic.cs) in a low-priority scheduled task and serves the JSON instantly.
    /// Plays come read-only from Playback Reporting's SQLite file (the rows its GetItems/PlayActivity endpoints return);
    /// SQLitePCL.pretty is the server's own copy, reached by reflection so no compile-time dependency is needed.
    /// </summary>
    public class LibraryStats : IServerEntryPoint
    {
        private static LibraryStats _current;
        internal static readonly string[] CleanupKinds = { "", "movies", "tvshows", "mixed", "homevideos" };
        private static readonly TimeSpan Debounce = TimeSpan.FromMinutes(30);

        private readonly ILibraryManager _library;
        private readonly IUserManager _users;
        private readonly IUserDataManager _userData;
        private readonly IDtoService _dto;
        private readonly ITaskManager _tasks;
        private readonly IServerConfigurationManager _config;
        private readonly ISessionManager _sessions;
        private readonly IJsonSerializer _json;
        private readonly MediaBrowser.Common.IApplicationHost _appHost;
        private readonly ILogger _logger;
        private readonly object _lock = new object();
        private readonly SemaphoreSlim _run = new SemaphoreSlim(1, 1);
        private StatsStore _store;
        private Timer _debounce;
        private bool _running, _libraryChanged, _userDataChanged;
        private int _playsSince;
        private string _error;
        private DateTime _queuedOnDemandUtc = DateTime.MinValue;

        public LibraryStats(ILibraryManager library, IUserManager users, IUserDataManager userData, IDtoService dto, ITaskManager tasks,
            IServerConfigurationManager config, ISessionManager sessions, IJsonSerializer json,
            MediaBrowser.Controller.IServerApplicationHost appHost, ILogManager logManager)
        {
            _library = library; _users = users; _userData = userData; _dto = dto; _tasks = tasks; _config = config;
            _sessions = sessions; _json = json; _appHost = appHost; _logger = logManager.GetLogger("CoveHelper");
        }

        private static PluginConfiguration Config => Plugin.Instance?.Configuration ?? new PluginConfiguration();

        private static string StorePath
        {
            get
            {
                var dir = Plugin.Instance?.DataFolderPath;
                return string.IsNullOrEmpty(dir) ? null : System.IO.Path.Combine(dir, "librarystats.json");
            }
        }

        public void Run()
        {
            _current = this;
            try
            {
                var p = StorePath;
                if (p != null && File.Exists(p)) _store = _json.DeserializeFromFile<StatsStore>(p);
            }
            catch (Exception ex) { _error = "Could not read librarystats.json: " + ex.Message; _logger.ErrorException("CoveHelper: Library Stats could not read librarystats.json", ex); }
            _library.ItemAdded += OnLibraryChanged;
            _library.ItemRemoved += OnLibraryChanged;
            _library.ItemUpdated += OnItemUpdated;
            _userData.UserDataSaved += OnUserData;
            _sessions.PlaybackStopped += OnPlaybackStopped;
            _logger.Info("CoveHelper: Library Stats started (LibraryStats={0}, last computed {1})", Config.LibraryStats, _store?.ComputedUtc ?? "never");
            if (Config.LibraryStats && _store == null) Arm(TimeSpan.FromMinutes(5));
        }

        public void Dispose()
        {
            _library.ItemAdded -= OnLibraryChanged;
            _library.ItemRemoved -= OnLibraryChanged;
            _library.ItemUpdated -= OnItemUpdated;
            _userData.UserDataSaved -= OnUserData;
            _sessions.PlaybackStopped -= OnPlaybackStopped;
            _debounce?.Dispose();
            if (_current == this) _current = null;
        }

        private static bool Counts(BaseItem i) => i is MediaBrowser.Controller.Entities.Movies.Movie || i is Series || i is Episode;

        private void OnLibraryChanged(object s, ItemChangeEventArgs e)
        {
            try { if (Config.LibraryStats && e?.Item != null && Counts(e.Item)) { _libraryChanged = true; Arm(Debounce); } } catch { }
        }

        private void OnItemUpdated(object s, ItemChangeEventArgs e)
        {
            try { if (Config.LibraryStats && e?.Item != null && Counts(e.Item)) _libraryChanged = true; } catch { }
        }

        private void OnUserData(object s, UserDataSaveEventArgs e) { _userDataChanged = true; }
        private void OnPlaybackStopped(object s, PlaybackStopEventArgs e) { Interlocked.Increment(ref _playsSince); }

        private void Arm(TimeSpan due)
        {
            lock (_lock)
            {
                if (_debounce == null) _debounce = new Timer(_ => Queue(), null, due, Timeout.InfiniteTimeSpan);
                else _debounce.Change(due, Timeout.InfiniteTimeSpan);
            }
        }

        private void Queue()
        {
            try { if (Config.LibraryStats) _tasks.QueueScheduledTask<LibraryStatsTask>(); }
            catch (Exception ex) { _logger.ErrorException("CoveHelper: Library Stats could not queue its task", ex); }
        }

        public static void QueueNow() => _current?.Queue();

        public static LibraryStatsStatusDto Snapshot()
        {
            var me = _current; var s = me?._store;
            return new LibraryStatsStatusDto
            {
                Enabled = Config.LibraryStats,
                Running = me != null && me._running,
                ComputedUtc = s?.ComputedUtc,
                DurationSeconds = s?.DurationSeconds,
                Items = s?.Cleanup?.Length ?? 0,
                PlaybackReportingAvailable = s?.PlaybackReportingAvailable,
                Error = me == null ? "Not running — restart the server." : me._error
            };
        }

        public static LibraryStatsInfoDto Info() => new LibraryStatsInfoDto { Enabled = Config.LibraryStats, ComputedUtc = _current?._store?.ComputedUtc };

        // ---------- serving ----------

        private static LibraryStats Me()
        {
            if (!Config.LibraryStats) throw new StatsException(404, "Library Stats is off (setting LibraryStats)");
            return _current ?? throw new StatsException(404, "Library Stats is not running");
        }

        private bool StaleBase(StatsStore s) =>
            s == null || s.ComputedDay != StatsLogic.DayString(DateTime.Now)
            || !DateTime.TryParse(s.ComputedUtc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var c)
            || DateTime.UtcNow - c > TimeSpan.FromHours(26);

        /// <summary>No result yet (first run pending): queue one (at most every 10 min) and answer Ready=false.</summary>
        private void KickIfMissing()
        {
            if (_store != null || _running) return;
            if (DateTime.UtcNow - _queuedOnDemandUtc < TimeSpan.FromMinutes(10)) return;
            _queuedOnDemandUtc = DateTime.UtcNow;
            Queue();
        }

        public static StatsInsightsResponse Insights(string range)
        {
            var me = Me(); var s = me._store;
            me.KickIfMissing();
            if (s == null) return new StatsInsightsResponse { Ready = false, Stale = true };
            var ranges = s.Insights ?? new InsightsRangeDto[0];
            if (!string.IsNullOrWhiteSpace(range))
            {
                ranges = ranges.Where(r => string.Equals(r.Range, range.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
                if (ranges.Length == 0 && s.PlaybackReportingAvailable) throw new StatsException(400, "Range must be month, year or all");
            }
            return new StatsInsightsResponse
            {
                Ready = true, ComputedUtc = s.ComputedUtc, Stale = me.StaleBase(s) || me._playsSince > 0,
                PlaybackReportingAvailable = s.PlaybackReportingAvailable, MaxDataAge = s.MaxDataAge, Ranges = ranges
            };
        }

        public static StatsYearResponse YearInReview(User caller, string userId, int? year)
        {
            var me = Me(); var s = me._store;
            if (caller == null) throw new StatsException(401, "Not signed in");
            bool admin = caller.Policy?.IsAdministrator == true;
            var want = caller.Id;
            if (!string.IsNullOrWhiteSpace(userId))
            {
                if (!Guid.TryParse(userId.Trim(), out want)) throw new StatsException(400, "Bad UserId");
                if (want != caller.Id && !admin) throw new StatsException(403, "Only admins can see another user's year");
            }
            me.KickIfMissing();
            var uid = want.ToString("N");
            if (s == null) return new StatsYearResponse { Ready = false, Stale = true, UserId = uid, Year = year ?? DateTime.Now.Year };
            // Cove: admins with Playback Reporting get the plays; everyone else the limited, played-items version.
            bool full = admin && s.PlaybackReportingAvailable;
            var stored = (full ? s.Years : s.LimitedYears)?.FirstOrDefault(y => y.UserId == uid);
            var years = stored?.Years ?? new[] { DateTime.Now.Year };
            int y0 = year ?? (years.Contains(DateTime.Now.Year) ? DateTime.Now.Year : years.FirstOrDefault());
            if (year == null && !years.Contains(y0) && years.Length > 0) y0 = years[0];
            var review = stored?.Reviews?.FirstOrDefault(r => r.Year == y0) ?? StatsLogic.Review(new StatsPlay[0], y0, new Dictionary<string, string[]>());
            return new StatsYearResponse
            {
                Ready = true, ComputedUtc = s.ComputedUtc, Stale = me.StaleBase(s) || me._playsSince > 0 || (!full && me._userDataChanged),
                PlaybackReportingAvailable = s.PlaybackReportingAvailable, Limited = !full, MaxDataAge = s.MaxDataAge,
                UserId = uid, UserName = s.Users?.FirstOrDefault(u => u.Id == uid)?.Name ?? (want == caller.Id ? caller.Name : ""),
                Year = y0, Years = years, Users = full ? s.Users : null, Review = review
            };
        }

        public static StatsCleanupResponse Cleanup(User caller, string libraryId, string type)
        {
            var me = Me(); var s = me._store;
            if (caller == null || caller.Policy?.IsAdministrator != true) throw new StatsException(403, "Admins only");
            me.KickIfMissing();
            if (s == null) return new StatsCleanupResponse { Ready = false, Stale = true };
            var uid = caller.Id.ToString("N");
            // The admin's own libraries (Cove: /Users/{me}/Views of the cleanup kinds), then only titles in them they can see.
            var libs = me.LibrariesFor(caller);
            var libIds = new HashSet<string>(libs.Select(l => l.Id));
            var items = (s.Cleanup ?? new CleanupItemDto[0])
                .Where(i => i.VisibleTo != null && i.VisibleTo.Contains(uid) && i.LibraryIds != null && i.LibraryIds.Any(libIds.Contains))
                .Where(i => string.IsNullOrEmpty(libraryId) || i.LibraryIds.Contains(libraryId))
                .Where(i => string.IsNullOrEmpty(type) || string.Equals(i.Type, type, StringComparison.OrdinalIgnoreCase))
                .Select(i => Strip(i, libIds)).ToArray();
            var sizes = items.Where(i => i.SizeBytes.HasValue).Select(i => i.SizeBytes.Value).ToList();
            return new StatsCleanupResponse
            {
                Ready = true, ComputedUtc = s.ComputedUtc, Stale = me.StaleBase(s) || me._libraryChanged || me._userDataChanged,
                Users = s.CleanupUsers, Libraries = libs, Items = items,
                Summary = new CleanupSummaryDto { Titles = items.Length, NeverWatched = items.Count(i => i.NeverWatched), SizeBytes = sizes.Count == 0 ? (long?)null : sizes.Sum() }
            };
        }

        private static CleanupItemDto Strip(CleanupItemDto i, HashSet<string> libIds)
        {
            var c = (CleanupItemDto)i.MemberwiseClonePublic();
            c.VisibleTo = null;
            c.LibraryIds = i.LibraryIds.Where(libIds.Contains).ToArray();
            return c;
        }

        private CleanupLibraryDto[] LibrariesFor(User user)
        {
            try
            {
                return _library.GetUserRootFolder().GetChildren(user).OfType<CollectionFolder>()
                    .Where(f => CleanupKinds.Contains((f.CollectionType ?? "").ToLowerInvariant()))
                    .Select(f => new CleanupLibraryDto { Id = f.InternalId.ToString(CultureInfo.InvariantCulture), Name = f.Name, CollectionType = f.CollectionType })
                    .ToArray();
            }
            catch (Exception ex) { _logger.ErrorException("CoveHelper: Library Stats could not read the libraries", ex); return new CleanupLibraryDto[0]; }
        }

        // ---------- computing ----------

        public static Task RunNowAsync(CancellationToken ct, IProgress<double> progress)
        {
            var me = _current ?? throw new InvalidOperationException("Library Stats is not running");
            return Task.Factory.StartNew(() => me.Compute(ct, progress), ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        private void Compute(CancellationToken ct, IProgress<double> progress)
        {
            if (!Config.LibraryStats) { _logger.Info("CoveHelper: Library Stats is off (LibraryStats=false); nothing to do"); return; }
            if (!_run.Wait(0)) return;
            var prio = Thread.CurrentThread.Priority;
            try { Thread.CurrentThread.Priority = ThreadPriority.BelowNormal; } catch { }
            _running = true;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var startUtc = DateTime.UtcNow;
            int playsAtStart = _playsSince;
            bool libAtStart = _libraryChanged, udAtStart = _userDataChanged;
            _libraryChanged = false; _userDataChanged = false;
            try
            {
                _logger.Info("CoveHelper: Library Stats run started");
                var today = DateTime.Now.Date;
                var allUsers = _users.GetUserList(new UserQuery()) ?? new User[0];
                var store = new StatsStore
                {
                    ComputedDay = StatsLogic.DayString(today),
                    Users = allUsers.Select(u => new StatsUserDto { Id = u.Id.ToString("N"), Name = u.Name, IsDisabled = u.Policy?.IsDisabled == true }).ToArray()
                };
                progress?.Report(2);

                // 1) Playback Reporting plays → Insights + Year in review
                var genres = new Dictionary<string, string[]>();
                Dictionary<string, List<StatsPlay>> plays = null;
                Dictionary<string, HashSet<string>> activeDays = null;
                for (int attempt = 1; attempt <= 3; attempt++)
                {
                    try
                    {
                        plays = ReadPlays(allUsers, today, out activeDays, out var maxAge, ct);
                        store.MaxDataAge = maxAge;
                        store.PlaybackReportingAvailable = plays != null;
                        store.PlaybackReportingError = null;
                        break;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        // e.g. SQLITE_BUSY while Playback Reporting writes: try again shortly
                        store.PlaybackReportingError = ex.Message;
                        if (attempt == 3) _logger.ErrorException("CoveHelper: Library Stats could not read Playback Reporting", ex);
                        else Thread.Sleep(3000);
                    }
                }
                progress?.Report(30);
                if (plays != null)
                {
                    store.Plays = plays.Values.Sum(l => l.Count);
                    foreach (var id in plays.Values.SelectMany(l => l).Select(p => p.ItemId).Distinct())
                    {
                        ct.ThrowIfCancellationRequested();
                        genres[id] = GenresOf(id);
                    }
                    store.Insights = BuildInsights(allUsers, plays, today, genres);
                    var minDay = StatsLogic.DayString(today.AddDays(-StatsLogic.RangeDays[3]));
                    store.Years = allUsers.Select(u =>
                    {
                        var uid = u.Id.ToString("N");
                        var ps = plays.TryGetValue(uid, out var l) ? l : new List<StatsPlay>();
                        var days = activeDays.TryGetValue(uid, out var d) ? d.Where(x => string.CompareOrdinal(x, minDay) >= 0) : Enumerable.Empty<string>();
                        var years = StatsLogic.Years(days, today);
                        var all = years.Concat(ps.Select(p => int.Parse(p.Day.Substring(0, 4), CultureInfo.InvariantCulture))).Distinct().OrderByDescending(y => y);
                        return new StoredYear { UserId = uid, Years = years, Reviews = all.Select(y => StatsLogic.Review(ps, y, genres)).Where(r => !r.IsEmpty || years.Contains(r.Year)).ToArray() };
                    }).ToArray();
                }
                progress?.Report(45);

                // 2) Limited Year in review (non-admins / no Playback Reporting): played movies + episodes per user
                store.LimitedYears = allUsers.Where(u => u.Policy?.IsDisabled != true).Select(u => { ct.ThrowIfCancellationRequested(); return LimitedYear(u, today); }).ToArray();
                progress?.Report(55);

                // 3) Cleanup
                store.Cleanup = BuildCleanup(allUsers.Where(u => u.Policy?.IsDisabled != true).ToArray(), ct, progress, out var libs);
                store.Libraries = libs;
                store.CleanupUsers = allUsers.Count(u => u.Policy?.IsDisabled != true);

                sw.Stop();
                store.DurationSeconds = Math.Round(sw.Elapsed.TotalSeconds, 1);
                store.ComputedUtc = startUtc.ToString("o", CultureInfo.InvariantCulture);
                _store = store;
                Interlocked.Add(ref _playsSince, -playsAtStart);
                _error = null;
                try { var p = StorePath; if (p != null) _json.SerializeToFile(store, p); }
                catch (Exception ex) { _logger.ErrorException("CoveHelper: Library Stats could not write librarystats.json", ex); }
                _logger.Info("CoveHelper: Library Stats done in {0:0.0} s: {1} plays (Playback Reporting {2}), {3} titles, {4} users",
                    sw.Elapsed.TotalSeconds, store.Plays, store.PlaybackReportingAvailable ? "read" : "not available", store.Cleanup.Length, allUsers.Length);
                progress?.Report(100);
            }
            catch (OperationCanceledException)
            {
                _libraryChanged |= libAtStart; _userDataChanged |= udAtStart;
                _logger.Info("CoveHelper: Library Stats run cancelled");
                throw;
            }
            catch (Exception ex)
            {
                _libraryChanged |= libAtStart; _userDataChanged |= udAtStart;
                _error = ex.Message;
                _logger.ErrorException("CoveHelper: Library Stats run failed", ex);
            }
            finally
            {
                _running = false;
                try { Thread.CurrentThread.Priority = prio; } catch { }
                _run.Release();
            }
        }

        private string[] GenresOf(string id)
        {
            try
            {
                if (!long.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) return new string[0];
                var item = _library.GetItemById(n);
                if (item == null) return new string[0];
                var g = item.Genres ?? new string[0];
                if (g.Length > 0) return g;
                if (item is Episode e && e.SeriesId != 0) return _library.GetItemById(e.SeriesId)?.Genres ?? new string[0];
                return new string[0];
            }
            catch { return new string[0]; }
        }

        private static InsightsRangeDto[] BuildInsights(User[] users, Dictionary<string, List<StatsPlay>> plays, DateTime today, Dictionary<string, string[]> genres)
        {
            var outp = new List<InsightsRangeDto>();
            foreach (var (name, idx) in new[] { ("month", 1), ("year", 2), ("all", 3) })
            {
                int n = StatsLogic.RangeDays[idx];
                bool hasPrev = name != "all";
                var cur = new HashSet<string>(StatsLogic.LastDays(n, today));
                var prev = hasPrev ? new HashSet<string>(StatsLogic.PreviousDays(n, today)) : new HashSet<string>();
                var c = new List<StatsPlay>(); var p = new List<StatsPlay>();
                foreach (var u in users)   // Cove: users in /Users order, each user's plays newest day first
                {
                    if (!plays.TryGetValue(u.Id.ToString("N"), out var ps)) continue;
                    c.AddRange(ps.Where(x => cur.Contains(x.Day)));
                    p.AddRange(ps.Where(x => prev.Contains(x.Day)));
                }
                outp.Add(new InsightsRangeDto
                {
                    Range = name, Days = n, FirstDay = StatsLogic.DayString(today.AddDays(-(n - 1))), LastDay = StatsLogic.DayString(today),
                    Data = StatsLogic.Insights(c, p, hasPrev, genres)
                });
            }
            return outp.ToArray();
        }

        // ---------- Playback Reporting (read-only) ----------

        /// <summary>
        /// Every user's plays as Cove loads them: days PlayActivity marks active (sum of PlayDuration-PauseDuration &gt; 0,
        /// types from type_filter_list, IgnoreSmallerThan, users in the plugin's hidden UserList left out), rows of those days
        /// as GetItems returns them (day 00:00:00 ≤ DateCreated ≤ day 23:59:59), plays under 60 s dropped.
        /// Order per user: newest day first, then DateCreated. Null when Playback Reporting isn't installed.
        /// </summary>
        private Dictionary<string, List<StatsPlay>> ReadPlays(User[] users, DateTime today, out Dictionary<string, HashSet<string>> active, out int? maxDataAge, CancellationToken ct)
        {
            active = new Dictionary<string, HashSet<string>>();
            maxDataAge = null;
            int ignoreSmaller = 0;
            object cfg = null;
            try { cfg = _config.GetConfiguration("playback_reporting"); } catch { }
            if (cfg != null)
            {
                try { var v = cfg.GetType().GetProperty("MaxDataAge")?.GetValue(cfg); if (v != null) maxDataAge = Convert.ToInt32(v, CultureInfo.InvariantCulture); } catch { }
                try { var v = cfg.GetType().GetProperty("IgnoreSmallerThan")?.GetValue(cfg); if (v != null) ignoreSmaller = Convert.ToInt32(v, CultureInfo.InvariantCulture); } catch { }
            }
            bool installed = false;
            try { installed = (_appHost.Plugins ?? new MediaBrowser.Common.Plugins.IPlugin[0]).Any(p => (p.Name ?? "").IndexOf("playback reporting", StringComparison.OrdinalIgnoreCase) >= 0); } catch { }
            var db = System.IO.Path.Combine(_config.ApplicationPaths.DataPath, "playback_reporting.db");
            if (!installed || !File.Exists(db)) return null;

            var byUser = users.ToDictionary(u => u.Id.ToString("N"), u => u.Name);
            var fromDay = StatsLogic.DayString(new DateTime(today.AddDays(-StatsLogic.RangeDays[3]).Year, 1, 1));
            var rows = new List<object[]>();
            var hidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var sql = SqliteReader.Open(db))
            {
                try { foreach (var r in sql.Query("SELECT UserId FROM UserList", 1)) if (r[0] != null) hidden.Add((string)r[0]); } catch { }
                var q = "SELECT rowid, DateCreated, UserId, ItemId, ItemType, ItemName, ClientName, PlaybackMethod, DeviceName, " +
                        "(PlayDuration - PauseDuration), RemoteAddress FROM PlaybackActivity WHERE DateCreated >= '" + fromDay + " 00:00:00' " +
                        "AND ItemType IS NOT NULL AND ItemType <> '' ORDER BY DateCreated, rowid";
                int n = 0;
                foreach (var r in sql.Query(q, 11))
                {
                    if ((++n & 1023) == 0) ct.ThrowIfCancellationRequested();
                    rows.Add(r);
                }
            }

            int Dur(object[] r) { int.TryParse(r[9] as string, NumberStyles.Integer, CultureInfo.InvariantCulture, out var d); return d; }
            string Uid(object[] r) => ((r[2] as string) ?? "").Replace("-", "").ToLowerInvariant();

            // PlayActivity: active days (any sum > 0) per user, hidden users excluded
            var sums = new Dictionary<string, Dictionary<string, long>>();
            foreach (var r in rows)
            {
                var dc = r[1] as string; if (dc == null || dc.Length < 10) continue;
                var uid = Uid(r); if (uid.Length == 0 || hidden.Contains(uid) || hidden.Contains((string)r[2] ?? "")) continue;
                var d = Dur(r);
                if (ignoreSmaller > 0 && !(d > ignoreSmaller)) continue;
                if (!sums.TryGetValue(uid, out var m)) sums[uid] = m = new Dictionary<string, long>();
                var day = dc.Substring(0, 10);
                m[day] = (m.TryGetValue(day, out var x) ? x : 0) + d;
            }
            foreach (var kv in sums) active[kv.Key] = new HashSet<string>(kv.Value.Where(x => x.Value > 0).Select(x => x.Key));

            var plays = new Dictionary<string, List<StatsPlay>>();
            foreach (var r in rows)
            {
                var dc = r[1] as string; if (dc == null || dc.Length < 10) continue;
                var uid = Uid(r);
                if (!byUser.TryGetValue(uid, out var uname) || !active.TryGetValue(uid, out var days)) continue;
                var day = dc.Substring(0, 10);
                if (!days.Contains(day) || !StatsLogic.InGetItemsDay(dc, day)) continue;
                var d = Dur(r);
                if (ignoreSmaller > 0 && !(d > ignoreSmaller)) continue;
                if (d < StatsLogic.MinSeconds) continue;
                var itemId = (r[3] as string) ?? ""; var name = (r[5] as string) ?? "";
                if (itemId.Length == 0 && name.Length == 0) continue;
                var rowid = r[0] as string;
                if (!plays.TryGetValue(uid, out var l)) plays[uid] = l = new List<StatsPlay>();
                l.Add(new StatsPlay
                {
                    Id = day + "-" + rowid, Day = day, Time = StatsLogic.PrTime(dc), ItemId = itemId, Name = name.Length == 0 ? "Unknown" : name,
                    Type = (r[4] as string) ?? "", Client = (r[6] as string) ?? "", Device = (r[8] as string) ?? "", Method = (r[7] as string) ?? "",
                    Seconds = d, RemoteAddress = (r[10] as string) ?? "", UserId = uid, UserName = uname
                });
            }
            // newest day first, inside a day by DateCreated (the read order; OrderBy is stable)
            foreach (var k in plays.Keys.ToList()) plays[k] = plays[k].OrderByDescending(p => p.Day, StringComparer.Ordinal).ToList();
            return plays;
        }

        // ---------- limited Year in review ----------

        /// <summary>Cove's fallback: IsPlayed movies + episodes, DatePlayed desc, at most 5000; one play per item on its
        /// UserData.LastPlayedDate (server local day/time) with the item's full length.</summary>
        private StoredYear LimitedYear(User user, DateTime today)
        {
            var uid = user.Id.ToString("N");
            var ps = new List<StatsPlay>();
            var genres = new Dictionary<string, string[]>();
            try
            {
                var q = new InternalItemsQuery(user)
                {
                    Recursive = true, IsPlayed = true, IncludeItemTypes = new[] { "Movie", "Episode" },
                    OrderBy = new[] { (ItemSortBy.DatePlayed, SortOrder.Descending) }, Limit = 5000
                };
                foreach (var item in _library.GetItemList(q))
                {
                    if (!item.IsVisibleStandalone(user)) continue;
                    var ud = _userData.GetUserData(user, item);
                    if (ud?.LastPlayedDate == null) continue;
                    var when = ud.LastPlayedDate.Value.LocalDateTime;
                    var id = item.InternalId.ToString(CultureInfo.InvariantCulture);
                    var type = item.GetType().Name;
                    var name = item.Name ?? "";
                    if (item is Episode e && !string.IsNullOrEmpty(e.SeriesName))
                        name = e.SeriesName + " - s" + (e.ParentIndexNumber ?? 0) + "e" + (e.IndexNumber ?? 0) + " - " + name;
                    ps.Add(new StatsPlay
                    {
                        Id = "f-" + id, Day = StatsLogic.DayString(when), Time = when.ToString("HH:mm", CultureInfo.InvariantCulture), ExactStart = when,
                        ItemId = id, Name = name, Type = type, Client = "", Device = "", Method = "", Seconds = (int)((item.RunTimeTicks ?? 0) / 10_000_000),
                        UserId = uid, UserName = user.Name
                    });
                    genres[id] = item.Genres ?? new string[0];
                }
            }
            catch (Exception ex) { _logger.ErrorException("CoveHelper: Library Stats could not read played items of " + user.Name, ex); }
            var years = StatsLogic.Years(ps.Select(p => p.Day), today);
            return new StoredYear { UserId = uid, Limited = true, Years = years, Reviews = years.Select(y => StatsLogic.Review(ps, y, genres)).ToArray() };
        }

        // ---------- Cleanup ----------

        private CleanupItemDto[] BuildCleanup(User[] enabled, CancellationToken ct, IProgress<double> progress, out CleanupLibraryDto[] libraries)
        {
            var all = _library.GetItemList(new InternalItemsQuery
            {
                Recursive = true, IncludeItemTypes = new[] { "Movie", "Series" }, IsVirtualItem = false,
                OrderBy = new[] { (ItemSortBy.SortName, SortOrder.Ascending) }
            }) ?? new BaseItem[0];
            var libs = new Dictionary<long, CleanupLibraryDto>();
            var items = new List<(BaseItem item, CleanupItemDto dto)>();
            foreach (var item in all)
            {
                ct.ThrowIfCancellationRequested();
                Folder[] folders;
                try { folders = _library.GetCollectionFolders(item) ?? new Folder[0]; } catch { continue; }
                var ok = folders.OfType<CollectionFolder>().Where(f => CleanupKinds.Contains((f.CollectionType ?? "").ToLowerInvariant())).ToList();
                if (ok.Count == 0) continue;
                foreach (var f in ok) if (!libs.ContainsKey(f.InternalId)) libs[f.InternalId] = new CleanupLibraryDto { Id = f.InternalId.ToString(CultureInfo.InvariantCulture), Name = f.Name, CollectionType = f.CollectionType };
                items.Add((item, new CleanupItemDto
                {
                    Id = item.InternalId.ToString(CultureInfo.InvariantCulture), Name = item.Name ?? "", Type = item is Series ? "Series" : "Movie",
                    LibraryIds = ok.Select(f => f.InternalId.ToString(CultureInfo.InvariantCulture)).ToArray()
                }));
            }
            libraries = libs.Values.ToArray();

            // Facts (Cove's admin call: DateCreated, ProviderIds, MediaSources, ratings, RecursiveItemCount, Path, one Primary image)
            var facts = new DtoOptions(new[] { ItemFields.DateCreated, ItemFields.ProviderIds, ItemFields.MediaSources, ItemFields.CriticRating,
                                               ItemFields.CommunityRating, ItemFields.RecursiveItemCount, ItemFields.Path })
            { EnableUserData = false, ImageTypes = new[] { ImageType.Primary }, ImageTypeLimit = 1 };
            for (int i = 0; i < items.Count; i += 100)
            {
                ct.ThrowIfCancellationRequested();
                var page = items.Skip(i).Take(100).ToList();
                var dtos = _dto.GetBaseItemDtos(page.Select(p => p.item).ToArray(), facts, null);
                for (int k = 0; k < page.Count && k < dtos.Length; k++)
                {
                    var d = dtos[k]; var c = page[k].dto;
                    c.ProductionYear = d.ProductionYear;
                    c.CommunityRating = d.CommunityRating; c.CriticRating = d.CriticRating;
                    c.DateCreated = d.DateCreated?.UtcDateTime.ToString("o", CultureInfo.InvariantCulture);
                    var sizes = (d.MediaSources ?? new MediaBrowser.Model.Dto.MediaSourceInfo[0]).Where(m => m.Size.HasValue).Select(m => m.Size.Value).ToList();
                    c.SizeBytes = c.Type == "Movie" && sizes.Count > 0 ? sizes.Sum() : (long?)null;
                    if (d.ProviderIds != null)
                    {
                        c.ProviderIds = d.ProviderIds.ToDictionary(x => x.Key, x => x.Value);
                        var t = d.ProviderIds.FirstOrDefault(x => string.Equals(x.Key, "tmdb", StringComparison.OrdinalIgnoreCase)).Value;
                        if (int.TryParse((t ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var tm)) c.TmdbId = tm;
                    }
                    if (d.ImageTags != null && d.ImageTags.TryGetValue(ImageType.Primary, out var tag)) c.PrimaryImageTag = tag;
                    c.RunTimeTicks = d.RunTimeTicks; c.RecursiveItemCount = d.RecursiveItemCount; c.Path = d.Path;
                }
                progress?.Report(55 + 15.0 * i / Math.Max(1, items.Count));
            }

            // Every enabled user's watch state (Cove: /Users/{u}/Items Recursive Movie,Series + UserData)
            var entries = items.ToDictionary(p => p.dto.Id, p => new List<CleanupEntryDto>());
            var visible = items.ToDictionary(p => p.dto.Id, p => new List<string>());
            var userOpts = new DtoOptions(new[] { ItemFields.RecursiveItemCount, ItemFields.UserDataPlayCount, ItemFields.UserDataLastPlayedDate })
            { EnableImages = false, EnableUserData = true };
            for (int u = 0; u < enabled.Length; u++)
            {
                var user = enabled[u]; var uid = user.Id.ToString("N");
                var mine = items.Where(p => { try { return p.item.IsVisibleStandalone(user); } catch { return false; } }).ToList();
                for (int i = 0; i < mine.Count; i += 200)
                {
                    ct.ThrowIfCancellationRequested();
                    var page = mine.Skip(i).Take(200).ToList();
                    var dtos = _dto.GetBaseItemDtos(page.Select(p => p.item).ToArray(), userOpts, user);
                    for (int k = 0; k < page.Count && k < dtos.Length; k++)
                    {
                        var d = dtos[k]; var ud = d.UserData;
                        var e = new CleanupEntryDto
                        {
                            UserId = uid, UserName = user.Name,
                            Played = ud?.Played ?? false, PlayCount = ud?.PlayCount ?? 0, PlaybackPositionTicks = ud?.PlaybackPositionTicks ?? 0,
                            PlayedPercentage = ud?.PlayedPercentage, UnplayedItemCount = ud?.UnplayedItemCount,
                            RecursiveItemCount = d.RecursiveItemCount ?? d.ChildCount, IsFavorite = ud?.IsFavorite ?? false, RunTimeTicks = d.RunTimeTicks
                        };
                        if (ud?.LastPlayedDate != null && ud.LastPlayedDate.Value.Year > 1)
                        {
                            e.LastPlayedUtc = ud.LastPlayedDate.Value.UtcDateTime;
                            e.LastPlayedDate = e.LastPlayedUtc.Value.ToString("o", CultureInfo.InvariantCulture);
                        }
                        var id = page[k].dto.Id;
                        visible[id].Add(uid);
                        entries[id].Add(e);
                    }
                }
                progress?.Report(70 + 28.0 * (u + 1) / Math.Max(1, enabled.Length));
            }

            foreach (var (item, c) in items)
            {
                bool folder = c.Type == "Series";
                var es = entries[c.Id];
                var s = StatsLogic.Summarize(es, es.Count, folder);
                c.UserCount = s.UserCount; c.WatchedBy = s.WatchedBy; c.InProgressBy = s.InProgressBy; c.PlayCount = s.PlayCount;
                c.Favourites = s.Favourites; c.NeverWatched = s.NeverWatched; c.WatchedFraction = s.WatchedFraction;
                c.LastPlayedDate = s.LastPlayed?.ToString("o", CultureInfo.InvariantCulture);
                c.Entries = es.Where(e => StatsLogic.Matters(e, folder)).ToArray();
                c.VisibleTo = visible[c.Id].ToArray();
            }
            return items.Select(p => p.dto).ToArray();
        }
    }

    internal static class CloneExt
    {
        private static readonly MethodInfo Mwc = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic);
        public static object MemberwiseClonePublic(this object o) => Mwc.Invoke(o, null);
    }

    public class LibraryStatsTask : IScheduledTask
    {
        public string Name => "Cove Helper: library statistics";
        public string Key => "CoveHelperLibraryStats";
        public string Description => "Pre-computes Cove's Insights, Year in review and Cleanup (Playback Reporting plays, every user's watch state) so those pages open instantly.";
        public string Category => "Cove Helper";

        public Task Execute(CancellationToken cancellationToken, IProgress<double> progress) => LibraryStats.RunNowAsync(cancellationToken, progress);

        public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => new[]
        {
            new TaskTriggerInfo { Type = TaskTriggerInfo.TriggerDaily, TimeOfDayTicks = TimeSpan.FromHours(3).Ticks }
        };
    }
}
