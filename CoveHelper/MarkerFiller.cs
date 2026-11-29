using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Serialization;
using MediaBrowser.Model.Tasks;
using CoveHelper.Configuration;

namespace CoveHelper
{
    /// <summary>One marker the plugin added (plugin data folder, markers.json). Only these are removed by Undo.</summary>
    public class AddedMarker
    {
        public long ItemId { get; set; }
        public string Item { get; set; }
        public int Type { get; set; }          // MarkerType as int
        public long Ticks { get; set; }
        public string Source { get; set; }     // "chapterName" | "season"
        public string AddedUtc { get; set; }
    }

    public class StoredMarkers
    {
        public int Version { get; set; } = 1;
        public AddedMarker[] Markers { get; set; }
    }

    public class MarkersStatusDto
    {
        public bool Enabled { get; set; }
        public bool FillCreditsFromSeason { get; set; }
        public bool Running { get; set; }
        public bool Busy { get; set; }
        public int IntrosFilled { get; set; }      // items that currently have a plugin-added intro
        public int CreditsFilled { get; set; }     // items that currently have a plugin-added credits marker
        public string LastRunUtc { get; set; }
        public int LastRunItems { get; set; }
        public int LastRunIntros { get; set; }
        public int LastRunCredits { get; set; }
        public string Error { get; set; }
    }

    public class ItemMarkersDto
    {
        public string ItemId { get; set; }
        public double? IntroStart { get; set; }
        public double? IntroEnd { get; set; }
        public double? CreditsStart { get; set; }
        /// <summary>"emby" (server / file), "chapterName", "season", or null when there is no marker.</summary>
        public string IntroSource { get; set; }
        public string CreditsSource { get; set; }
    }

    public class UndoMarkersDto
    {
        public int ItemsChanged { get; set; }
        public int MarkersRemoved { get; set; }
        public bool FillMarkersTurnedOff { get; set; }
        public string Error { get; set; }
    }

    /// <summary>
    /// Marker Filler: adds MISSING IntroStart/IntroEnd/CreditsStart markers to Emby's own chapter store
    /// (IItemRepository.SaveChapters), so every client (Emby web, Cove, TV apps) sees them in Item.Chapters.
    /// Sources: chapter names (multi-language), then for episodes the season's median credits lead.
    /// Never changes or removes a marker it did not add. Emby's "Detect Episode Intros" and metadata refreshes
    /// rewrite the chapter list and may drop plugin markers; the next run adds them again.
    /// </summary>
    public class MarkerFiller : IServerEntryPoint
    {
        private static MarkerFiller _current;
        private static readonly TimeSpan Debounce = TimeSpan.FromMinutes(10);

        private readonly ILibraryManager _libraryManager;
        private readonly IItemRepository _repo;
        private readonly ITaskManager _taskManager;
        private readonly IJsonSerializer _json;
        private readonly ILogger _logger;
        private readonly object _lock = new object();
        private readonly SemaphoreSlim _run = new SemaphoreSlim(1, 1);
        private List<AddedMarker> _added = new List<AddedMarker>();
        private Timer _debounce;
        private string _lastRunUtc, _error;
        private int _lastItems, _lastIntros, _lastCredits;
        private bool _busy, _firstWriteLogged;

        public MarkerFiller(ILibraryManager libraryManager, IItemRepository repo, ITaskManager taskManager, IJsonSerializer json, ILogManager logManager)
        {
            _libraryManager = libraryManager;
            _repo = repo;
            _taskManager = taskManager;
            _json = json;
            _logger = logManager.GetLogger("CoveHelper");
        }

        private static PluginConfiguration Config => Plugin.Instance?.Configuration ?? new PluginConfiguration();

        private string StorePath
        {
            get
            {
                var dir = Plugin.Instance?.DataFolderPath;
                return string.IsNullOrEmpty(dir) ? null : Path.Combine(dir, "markers.json");
            }
        }

        public void Run()
        {
            _current = this;
            try
            {
                var p = StorePath;
                if (p != null && File.Exists(p))
                    _added = (_json.DeserializeFromFile<StoredMarkers>(p)?.Markers ?? new AddedMarker[0]).ToList();
            }
            catch (Exception ex) { _error = "Could not read markers.json: " + ex.Message; _logger.ErrorException("CoveHelper: Marker Filler could not read markers.json", ex); }
            _libraryManager.ItemAdded += OnItemChanged;
            _libraryManager.ItemUpdated += OnItemChanged;
            _logger.Info("CoveHelper: Marker Filler started (FillMarkers={0}, FillCreditsFromSeason={1}, {2} plugin marker(s) on record)",
                Config.FillMarkers, Config.FillCreditsFromSeason, _added.Count);
        }

        public void Dispose()
        {
            _libraryManager.ItemAdded -= OnItemChanged;
            _libraryManager.ItemUpdated -= OnItemChanged;
            _debounce?.Dispose();
            if (_current == this) _current = null;
        }

        private void OnItemChanged(object sender, ItemChangeEventArgs e)
        {
            try
            {
                if (!Config.FillMarkers || !(e?.Item is Episode || e?.Item is Movie)) return;
                lock (_lock)
                {
                    if (_debounce == null) _debounce = new Timer(_ => QueueTask(), null, Debounce, Timeout.InfiniteTimeSpan);
                    else _debounce.Change(Debounce, Timeout.InfiniteTimeSpan);
                }
            }
            catch { }
        }

        private void QueueTask()
        {
            try { if (Config.FillMarkers) _taskManager.QueueScheduledTask<MarkerFillerTask>(); }
            catch (Exception ex) { _logger.ErrorException("CoveHelper: Marker Filler could not queue its task", ex); }
        }

        public static void QueueNow() => _current?.QueueTask();

        public static MarkersStatusDto Snapshot()
        {
            var me = _current;
            var c = Config;
            if (me == null) return new MarkersStatusDto { Enabled = c.FillMarkers, FillCreditsFromSeason = c.FillCreditsFromSeason };
            lock (me._lock)
                return new MarkersStatusDto
                {
                    Enabled = c.FillMarkers,
                    FillCreditsFromSeason = c.FillCreditsFromSeason,
                    Running = true,
                    Busy = me._busy,
                    IntrosFilled = me._added.Where(a => a.Type == MarkerLogic.IntroStart).Select(a => a.ItemId).Distinct().Count(),
                    CreditsFilled = me._added.Where(a => a.Type == MarkerLogic.CreditsStart).Select(a => a.ItemId).Distinct().Count(),
                    LastRunUtc = me._lastRunUtc,
                    LastRunItems = me._lastItems,
                    LastRunIntros = me._lastIntros,
                    LastRunCredits = me._lastCredits,
                    Error = me._error
                };
        }

        private void Save()
        {
            var p = StorePath;
            if (p == null) return;
            StoredMarkers s;
            lock (_lock) s = new StoredMarkers { Markers = _added.ToArray() };
            Directory.CreateDirectory(Path.GetDirectoryName(p));
            _json.SerializeToFile(s, p);
        }

        private static List<ChapterLite> Lite(List<ChapterInfo> ch) => ch.Select(c => new ChapterLite(c.Name, c.StartPositionTicks, (int)c.MarkerType)).ToList();

        private bool IsOurs(long itemId, ChapterInfo c)
        {
            lock (_lock) return _added.Any(a => a.ItemId == itemId && a.Type == (int)c.MarkerType && Math.Abs(a.Ticks - c.StartPositionTicks) < 10_000_000L);
        }

        private static string Display(BaseItem item)
        {
            if (item is Episode ep)
                return (ep.SeriesName ?? "?") + " S" + (ep.ParentIndexNumber ?? 0).ToString("00") + "E" + (ep.IndexNumber ?? 0).ToString("00");
            return item.Name;
        }

        public static Task RunNowAsync(CancellationToken ct, IProgress<double> progress)
        {
            var me = _current;
            if (me == null) throw new InvalidOperationException("Marker Filler is not running");
            return me.FillAsync(ct, progress);
        }

        private async Task FillAsync(CancellationToken ct, IProgress<double> progress)
        {
            if (!Config.FillMarkers) { _logger.Info("CoveHelper: Marker Filler is off (FillMarkers=false); nothing to do"); return; }
            if (!await _run.WaitAsync(0, ct).ConfigureAwait(false)) return;
            _busy = true;
            int items = 0, intros = 0, credits = 0;
            try
            {
                var all = _libraryManager.GetItemList(new InternalItemsQuery
                {
                    IncludeItemTypes = new[] { typeof(Episode).Name, typeof(Movie).Name },
                    Recursive = true,
                    IsVirtualItem = false
                }).Where(i => (i.RunTimeTicks ?? 0) > 0).ToArray();
                _logger.Info("CoveHelper: Marker Filler run started ({0} movies/episodes)", all.Length);

                var chapters = new Dictionary<long, List<ChapterInfo>>();
                var seasonPending = new List<BaseItem>();
                for (int i = 0; i < all.Length; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var item = all[i];
                    items++;
                    List<ChapterInfo> ch;
                    try { ch = _repo.GetChapters(item) ?? new List<ChapterInfo>(); }
                    catch (Exception ex) { _logger.Debug("CoveHelper: Marker Filler GetChapters failed for {0}: {1}", item.InternalId, ex.Message); continue; }
                    var g = MarkerLogic.FromChapterNames(Lite(ch), item.RunTimeTicks ?? 0);
                    var add = new List<ChapterInfo>();
                    if (g.IntroStart.HasValue && g.IntroEnd.HasValue)
                    {
                        add.Add(new ChapterInfo { Name = "Intro", StartPositionTicks = g.IntroStart.Value, MarkerType = MarkerType.IntroStart });
                        add.Add(new ChapterInfo { Name = "Intro end", StartPositionTicks = g.IntroEnd.Value, MarkerType = MarkerType.IntroEnd });
                    }
                    if (g.CreditsStart.HasValue)
                        add.Add(new ChapterInfo { Name = "Credits", StartPositionTicks = g.CreditsStart.Value, MarkerType = MarkerType.CreditsStart });
                    if (add.Count > 0)
                    {
                        ch = Write(item, ch, add, "chapterName");
                        if (ch == null) continue;
                        if (g.IntroStart.HasValue) intros++;
                        if (g.CreditsStart.HasValue) credits++;
                    }
                    chapters[item.InternalId] = ch;
                    if (item is Episode && !ch.Any(c => c.MarkerType == MarkerType.CreditsStart)) seasonPending.Add(item);
                    if (i % 50 == 0) progress?.Report(80.0 * i / Math.Max(1, all.Length));
                }

                if (Config.FillCreditsFromSeason && seasonPending.Count > 0)
                {
                    // season key: series + season number; references = episodes whose credits are NOT season guesses
                    var bySeason = all.OfType<Episode>().Where(e => e.ParentIndexNumber.HasValue && chapters.ContainsKey(e.InternalId))
                        .GroupBy(e => e.SeriesId + ":" + e.ParentIndexNumber.Value).ToDictionary(gr => gr.Key, gr => gr.ToList());
                    int n = 0;
                    foreach (var item in seasonPending.OfType<Episode>())
                    {
                        ct.ThrowIfCancellationRequested();
                        progress?.Report(80 + 20.0 * (n++) / seasonPending.Count);
                        if (!item.ParentIndexNumber.HasValue || !bySeason.TryGetValue(item.SeriesId + ":" + item.ParentIndexNumber.Value, out var season)) continue;
                        var refs = new List<KeyValuePair<long, long>>();
                        foreach (var sib in season)
                        {
                            if (sib.InternalId == item.InternalId) continue;
                            var cs = chapters[sib.InternalId].FirstOrDefault(c => c.MarkerType == MarkerType.CreditsStart);
                            if (cs == null || IsSeasonGuess(sib.InternalId)) continue;
                            refs.Add(new KeyValuePair<long, long>(sib.RunTimeTicks ?? 0, cs.StartPositionTicks));
                        }
                        var t = MarkerLogic.FromSeason(refs, item.RunTimeTicks ?? 0);
                        if (!t.HasValue) continue;
                        var add = new List<ChapterInfo> { new ChapterInfo { Name = "Credits", StartPositionTicks = t.Value, MarkerType = MarkerType.CreditsStart } };
                        if (Write(item, chapters[item.InternalId], add, "season") != null) credits++;
                    }
                }

                lock (_lock) { _lastRunUtc = DateTimeOffset.UtcNow.ToString("o"); _lastItems = items; _lastIntros = intros; _lastCredits = credits; _error = null; }
                Save();
                _logger.Info("CoveHelper: Marker Filler run done: {0} item(s) checked, {1} intro(s) and {2} credits marker(s) added", items, intros, credits);
            }
            catch (OperationCanceledException) { _logger.Info("CoveHelper: Marker Filler run cancelled"); try { Save(); } catch { } throw; }
            catch (Exception ex)
            {
                lock (_lock) _error = ex.Message;
                _logger.ErrorException("CoveHelper: Marker Filler run failed", ex);
                try { Save(); } catch { }
                throw;
            }
            finally { _busy = false; progress?.Report(100); _run.Release(); }
        }

        private bool IsSeasonGuess(long itemId) { lock (_lock) return _added.Any(a => a.ItemId == itemId && a.Type == MarkerLogic.CreditsStart && a.Source == "season"); }

        /// <summary>Re-reads the chapters right before writing (Emby may have changed them) and only adds types still missing.</summary>
        private List<ChapterInfo> Write(BaseItem item, List<ChapterInfo> _, List<ChapterInfo> add, string source)
        {
            try
            {
                var fresh = _repo.GetChapters(item) ?? new List<ChapterInfo>();
                add = add.Where(a =>
                    a.MarkerType == MarkerType.CreditsStart ? !fresh.Any(c => c.MarkerType == MarkerType.CreditsStart)
                    : !fresh.Any(c => c.MarkerType == MarkerType.IntroStart || c.MarkerType == MarkerType.IntroEnd)).ToList();
                if (add.Count == 0) return fresh;
                var list = fresh.Concat(add).OrderBy(c => c.StartPositionTicks).ThenBy(c => (int)c.MarkerType).ToList();
                _repo.SaveChapters(item.InternalId, list);
                var now = DateTimeOffset.UtcNow.ToString("o");
                lock (_lock)
                {
                    foreach (var a in add)
                    {
                        _added.RemoveAll(x => x.ItemId == item.InternalId && x.Type == (int)a.MarkerType);
                        _added.Add(new AddedMarker { ItemId = item.InternalId, Item = Display(item), Type = (int)a.MarkerType, Ticks = a.StartPositionTicks, Source = source, AddedUtc = now });
                    }
                }
                if (!_firstWriteLogged) { _firstWriteLogged = true; _logger.Info("CoveHelper: Marker Filler first marker written: {0} ({1})", Display(item), source); }
                else if (Config.VerboseLogging) _logger.Info("CoveHelper: Marker Filler {0}: {1} marker(s) from {2}", Display(item), add.Count, source);
                return list;
            }
            catch (Exception ex)
            {
                _logger.ErrorException("CoveHelper: Marker Filler could not save chapters for " + item.InternalId, ex);
                lock (_lock) _error = "SaveChapters failed: " + ex.Message;
                return null;
            }
        }

        public static ItemMarkersDto ForItem(string itemId)
        {
            var me = _current;
            if (me == null) return null;
            var item = me._libraryManager.GetItemById(itemId);
            if (item == null) return null;
            var ch = me._repo.GetChapters(item) ?? new List<ChapterInfo>();
            var dto = new ItemMarkersDto { ItemId = itemId };
            string Src(MarkerType t)
            {
                lock (me._lock) return me._added.FirstOrDefault(a => a.ItemId == item.InternalId && a.Type == (int)t && ch.Any(c => c.MarkerType == t && Math.Abs(c.StartPositionTicks - a.Ticks) < 10_000_000L))?.Source ?? "emby";
            }
            var i1 = ch.FirstOrDefault(c => c.MarkerType == MarkerType.IntroStart);
            var i2 = ch.FirstOrDefault(c => c.MarkerType == MarkerType.IntroEnd);
            var cr = ch.FirstOrDefault(c => c.MarkerType == MarkerType.CreditsStart);
            if (i1 != null) { dto.IntroStart = i1.StartPositionTicks / 1e7; dto.IntroSource = Src(MarkerType.IntroStart); }
            if (i2 != null) dto.IntroEnd = i2.StartPositionTicks / 1e7;
            if (cr != null) { dto.CreditsStart = cr.StartPositionTicks / 1e7; dto.CreditsSource = Src(MarkerType.CreditsStart); }
            return dto;
        }

        /// <summary>Removes only markers the plugin added (same type, within 1 s of the recorded position) and turns FillMarkers off.</summary>
        public static UndoMarkersDto Undo()
        {
            var me = _current;
            if (me == null) return new UndoMarkersDto { Error = "Marker Filler is not running" };
            var r = new UndoMarkersDto();
            if (!me._run.Wait(TimeSpan.FromSeconds(30))) return new UndoMarkersDto { Error = "A fill run is busy; try again in a minute" };
            try
            {
                var plugin = Plugin.Instance;
                if (plugin != null && plugin.Configuration.FillMarkers)
                {
                    plugin.Configuration.FillMarkers = false;
                    plugin.SaveConfiguration();
                    r.FillMarkersTurnedOff = true;
                }
                List<IGrouping<long, AddedMarker>> groups;
                lock (me._lock) groups = me._added.GroupBy(a => a.ItemId).ToList();
                var keep = new List<AddedMarker>();
                foreach (var g in groups)
                {
                    try
                    {
                        var item = me._libraryManager.GetItemById(g.Key);
                        if (item == null) continue;   // item gone: nothing to remove
                        var ch = me._repo.GetChapters(item) ?? new List<ChapterInfo>();
                        int before = ch.Count;
                        ch.RemoveAll(c => c.MarkerType != MarkerType.Chapter && g.Any(a => a.Type == (int)c.MarkerType && Math.Abs(a.Ticks - c.StartPositionTicks) < 10_000_000L));
                        if (ch.Count != before)
                        {
                            me._repo.SaveChapters(item.InternalId, ch);
                            r.ItemsChanged++;
                            r.MarkersRemoved += before - ch.Count;
                        }
                    }
                    catch (Exception ex)
                    {
                        keep.AddRange(g);
                        r.Error = ex.Message;
                        me._logger.ErrorException("CoveHelper: Marker Filler undo failed for " + g.Key, ex);
                    }
                }
                lock (me._lock) me._added = keep;
                me.Save();
                me._logger.Info("CoveHelper: Marker Filler undo: {0} marker(s) removed from {1} item(s); FillMarkers is now off", r.MarkersRemoved, r.ItemsChanged);
            }
            finally { me._run.Release(); }
            return r;
        }
    }

    public class MarkerFillerTask : IScheduledTask
    {
        public string Name => "Cove Helper: fill missing markers";
        public string Key => "CoveHelperFillMarkers";
        public string Description => "Adds missing intro and credits markers from chapter names and, for episodes, from the rest of the season. Never changes existing markers.";
        public string Category => "Cove Helper";

        public Task Execute(CancellationToken cancellationToken, IProgress<double> progress) => MarkerFiller.RunNowAsync(cancellationToken, progress);

        public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => new[]
        {
            new TaskTriggerInfo { Type = TaskTriggerInfo.TriggerDaily, TimeOfDayTicks = TimeSpan.FromHours(4).Ticks }
        };
    }
}
