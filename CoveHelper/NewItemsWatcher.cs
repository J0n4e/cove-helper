using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Querying;
using MediaBrowser.Model.Serialization;
using CoveHelper.Configuration;

namespace CoveHelper
{
    /// <summary>One "item added" event as sent to Cove (WebSocket "CoveHelperItemsAdded" and GET /CoveHelper/Added).</summary>
    public class NewItemDto
    {
        public string Id { get; set; }
        public string[] OtherIds { get; set; }
        public string Name { get; set; }
        public string Type { get; set; }
        public int? Year { get; set; }
        public string SeriesName { get; set; }
        public string SeriesId { get; set; }
        public int? SeasonNumber { get; set; }
        public int? EpisodeNumber { get; set; }
        public string DateCreated { get; set; }
        public string[] LibraryNames { get; set; }
    }

    public class NewItemsMessage
    {
        public NewItemDto[] Items { get; set; }
    }

    public class AddedResponse
    {
        public NewItemDto[] Items { get; set; }
        public string Now { get; set; }
    }

    /// <summary>Persisted event (plugin data folder, newitems.json).</summary>
    public class StoredNewItem
    {
        public long[] Ids { get; set; }          // first = primary
        public string Name { get; set; }
        public string Type { get; set; }
        public int? Year { get; set; }
        public string SeriesName { get; set; }
        public long? SeriesId { get; set; }
        public int? SeasonNumber { get; set; }
        public int? EpisodeNumber { get; set; }
        public DateTimeOffset DateCreated { get; set; }
        public DateTimeOffset SettledUtc { get; set; }
        public string[] LibraryNames { get; set; }
        public string[] Keys { get; set; }
    }

    public class StoredNewItems
    {
        public int Version { get; set; } = 1;
        public long Sent { get; set; }
        public long Deduplicated { get; set; }
        public StoredNewItem[] Items { get; set; }
    }

    public class NewItemsStatusDto
    {
        public bool Enabled { get; set; }
        public bool Running { get; set; }
        public int DelaySeconds { get; set; }
        public int Pending { get; set; }
        public long Sent { get; set; }
        public long Deduplicated { get; set; }
        public string LastSentUtc { get; set; }
        public string LastItem { get; set; }
        public string Error { get; set; }
    }

    /// <summary>
    /// Watches ILibraryManager.ItemAdded for movies, episodes and new series, waits until the item has settled
    /// (no ItemUpdated for NotifyDelaySeconds and a real name, i.e. metadata/ffprobe done — Emby's own
    /// "new content" notification simply waits 40 s after the last event), merges copies of the same media in
    /// several libraries (6 h window), batches everything settled within 10 s into one message and pushes it
    /// per user (only items that user can see) as WebSocket message "CoveHelperItemsAdded".
    /// </summary>
    public class NewItemsWatcher : IServerEntryPoint
    {
        public const string MessageType = "CoveHelperItemsAdded";
        private const int Keep = 200;
        private const int MaxPerMessage = 100;
        private static readonly TimeSpan BatchWindow = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan MaxExtraWait = TimeSpan.FromMinutes(10);

        private static NewItemsWatcher _current;

        private readonly ILibraryManager _libraryManager;
        private readonly ISessionManager _sessionManager;
        private readonly IUserManager _userManager;
        private readonly IJsonSerializer _json;
        private readonly ILogger _logger;
        private readonly object _lock = new object();
        private readonly Dictionary<long, Pending> _pending = new Dictionary<long, Pending>();
        private readonly List<StoredNewItem> _batch = new List<StoredNewItem>();
        private DateTimeOffset _batchStart;
        private List<StoredNewItem> _events = new List<StoredNewItem>(); // oldest first
        private long _sent, _dedup;
        private string _lastSentUtc, _lastItem, _error;
        private Timer _timer;
        private bool _firstSendLogged, _dirty;

        private sealed class Pending
        {
            public long Id;
            public DateTimeOffset Added, LastChange;
        }

        public NewItemsWatcher(ILibraryManager libraryManager, ISessionManager sessionManager, IUserManager userManager, IJsonSerializer json, ILogManager logManager)
        {
            _libraryManager = libraryManager;
            _sessionManager = sessionManager;
            _userManager = userManager;
            _json = json;
            _logger = logManager.GetLogger("CoveHelper");
        }

        private static PluginConfiguration Config => Plugin.Instance?.Configuration ?? new PluginConfiguration();
        private static TimeSpan Delay => TimeSpan.FromSeconds(Math.Max(5, Math.Min(3600, Config.NotifyDelaySeconds)));

        private string StorePath
        {
            get
            {
                var dir = Plugin.Instance?.DataFolderPath;
                return string.IsNullOrEmpty(dir) ? null : Path.Combine(dir, "newitems.json");
            }
        }

        public static string Iso(DateTimeOffset d) => d.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

        public void Run()
        {
            _current = this;
            Load();
            _libraryManager.ItemAdded += OnItemAdded;
            _libraryManager.ItemUpdated += OnItemUpdated;
            _libraryManager.ItemRemoved += OnItemRemoved;
            _timer = new Timer(_ => Tick(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
            _logger.Info("CoveHelper: New Items started (NotifyNewItems={0}, delay {1} s, {2} stored event(s))", Config.NotifyNewItems, (int)Delay.TotalSeconds, _events.Count);
        }

        public static NewItemsStatusDto Snapshot()
        {
            var me = _current;
            if (me == null) return new NewItemsStatusDto { Enabled = Config.NotifyNewItems, DelaySeconds = (int)Delay.TotalSeconds };
            lock (me._lock)
                return new NewItemsStatusDto
                {
                    Enabled = Config.NotifyNewItems,
                    Running = true,
                    DelaySeconds = (int)Delay.TotalSeconds,
                    Pending = me._pending.Count + me._batch.Count,
                    Sent = me._sent,
                    Deduplicated = me._dedup,
                    LastSentUtc = me._lastSentUtc,
                    LastItem = me._lastItem,
                    Error = me._error
                };
        }

        // ---------- events ----------

        private static bool Wanted(BaseItem item)
        {
            if (item == null || item.IsVirtualItem || item.ExtraType.HasValue) return false;
            return item is Movie || item is Episode || item is Series;
        }

        private void OnItemAdded(object sender, ItemChangeEventArgs e)
        {
            try
            {
                if (!Config.NotifyNewItems || !Wanted(e?.Item)) return;
                var now = DateTimeOffset.UtcNow;
                lock (_lock) _pending[e.Item.InternalId] = new Pending { Id = e.Item.InternalId, Added = now, LastChange = now };
            }
            catch (Exception ex) { _logger.ErrorException("CoveHelper: New Items ItemAdded error", ex); }
        }

        private void OnItemUpdated(object sender, ItemChangeEventArgs e)
        {
            try
            {
                if (e?.Item == null) return;
                lock (_lock) if (_pending.TryGetValue(e.Item.InternalId, out var p)) p.LastChange = DateTimeOffset.UtcNow;
            }
            catch { }
        }

        private void OnItemRemoved(object sender, ItemChangeEventArgs e)
        {
            try { if (e?.Item != null) lock (_lock) _pending.Remove(e.Item.InternalId); } catch { }
        }

        // ---------- settle / dedupe / batch ----------

        private static bool HasMetadata(BaseItem item)
        {
            if (string.IsNullOrWhiteSpace(item.Name)) return false;
            if (item is Series) return true; // folder name is the usual series name
            var file = string.IsNullOrEmpty(item.Path) ? null : Path.GetFileNameWithoutExtension(item.Path);
            if (file != null && string.Equals(file, item.Name, StringComparison.OrdinalIgnoreCase) && (item.ProviderIds == null || item.ProviderIds.Count == 0)) return false;
            if (item is Episode && !item.IndexNumber.HasValue) return false;
            return true;
        }

        private int _ticking;

        private void Tick()
        {
            if (Interlocked.Exchange(ref _ticking, 1) == 1) return;
            try
            {
                var now = DateTimeOffset.UtcNow;
                List<Pending> due;
                lock (_lock) due = _pending.Values.Where(p => now - p.LastChange >= Delay).ToList();
                foreach (var p in due)
                {
                    var item = _libraryManager.GetItemById(p.Id);
                    if (item == null || !Wanted(item)) { lock (_lock) _pending.Remove(p.Id); continue; }
                    if (!HasMetadata(item) && now - p.Added < Delay + MaxExtraWait) continue; // wait for the metadata, at most 10 min more
                    lock (_lock) _pending.Remove(p.Id);
                    Settle(item, now);
                }
                List<StoredNewItem> send = null;
                lock (_lock)
                {
                    if (_batch.Count > 0 && now - _batchStart >= BatchWindow) { send = _batch.ToList(); _batch.Clear(); }
                }
                if (send != null) Send(send);
                if (_dirty) Save();
            }
            catch (Exception ex)
            {
                _error = ex.Message;
                _logger.ErrorException("CoveHelper: New Items error", ex);
            }
            finally { Interlocked.Exchange(ref _ticking, 0); }
        }

        private void Settle(BaseItem item, DateTimeOffset now)
        {
            var ev = ToStored(item, now);
            lock (_lock)
            {
                // Same media already pending in this batch or recently sent? Merge, do not send twice.
                var cand = _batch.Concat(_events).ToList();
                var idx = NewItemsDedupe.FindMatch(ev.Keys, ev.SettledUtc, cand.Select(c => (c.Keys, c.SettledUtc)).ToList());
                if (idx >= 0)
                {
                    var hit = cand[idx];
                    if (!hit.Ids.Contains(item.InternalId)) hit.Ids = hit.Ids.Concat(new[] { item.InternalId }).ToArray();
                    hit.LibraryNames = (hit.LibraryNames ?? new string[0]).Concat(ev.LibraryNames).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                    hit.Keys = hit.Keys.Concat(ev.Keys).Distinct().ToArray();
                    _dedup++;
                    _dirty = true;
                    _logger.Info("CoveHelper: New Items: {0} is the same media as an earlier event (merged, not sent twice)", ev.Name);
                    return;
                }
                if (_batch.Count == 0) _batchStart = now;
                _batch.Add(ev);
            }
        }

        private StoredNewItem ToStored(BaseItem item, DateTimeOffset now)
        {
            var m = new MediaIdentity
            {
                Type = item.GetType().Name,
                Name = item.Name,
                Year = item.ProductionYear,
                ProviderIds = item.ProviderIds == null ? null : new Dictionary<string, string>(item.ProviderIds, StringComparer.OrdinalIgnoreCase)
            };
            var ev = new StoredNewItem
            {
                Ids = new[] { item.InternalId },
                Name = item.Name,
                Type = m.Type,
                Year = item.ProductionYear,
                DateCreated = item.DateCreated == default(DateTimeOffset) ? now : item.DateCreated,
                SettledUtc = now
            };
            if (item is Episode ep)
            {
                var series = ep.Series;
                ev.SeriesName = ep.SeriesName ?? series?.Name;
                ev.SeriesId = series?.InternalId;
                ev.SeasonNumber = ep.ParentIndexNumber;
                ev.EpisodeNumber = ep.IndexNumber;
                m.SeriesName = ev.SeriesName;
                m.SeasonNumber = ev.SeasonNumber;
                m.EpisodeNumber = ev.EpisodeNumber;
                m.SeriesProviderIds = series?.ProviderIds == null ? null : new Dictionary<string, string>(series.ProviderIds, StringComparer.OrdinalIgnoreCase);
            }
            try { ev.LibraryNames = (_libraryManager.GetCollectionFolders(item) ?? new Folder[0]).Select(f => f.Name).Where(n => !string.IsNullOrEmpty(n)).Distinct().ToArray(); }
            catch { ev.LibraryNames = new string[0]; }
            ev.Keys = NewItemsDedupe.Keys(m);
            return ev;
        }

        // ---------- per-user view + send ----------

        /// <summary>The event as this user sees it (visible copies only), or null when the user can see none.</summary>
        private NewItemDto ForUser(StoredNewItem ev, User user)
        {
            var visible = new List<long>();
            var libs = new List<string>();
            foreach (var id in ev.Ids)
            {
                var item = _libraryManager.GetItemById(id);
                if (item == null) continue;
                bool ok;
                try { ok = item.IsVisibleStandalone(user); } catch { ok = false; }
                if (!ok) continue;
                visible.Add(id);
                try { libs.AddRange((_libraryManager.GetCollectionFolders(item) ?? new Folder[0]).Select(f => f.Name)); } catch { }
            }
            if (visible.Count == 0) return null;
            return new NewItemDto
            {
                Id = visible[0].ToString(CultureInfo.InvariantCulture),
                OtherIds = visible.Skip(1).Select(i => i.ToString(CultureInfo.InvariantCulture)).ToArray(),
                Name = ev.Name,
                Type = ev.Type,
                Year = ev.Year,
                SeriesName = ev.SeriesName,
                SeriesId = ev.SeriesId?.ToString(CultureInfo.InvariantCulture),
                SeasonNumber = ev.SeasonNumber,
                EpisodeNumber = ev.EpisodeNumber,
                DateCreated = Iso(ev.DateCreated),
                LibraryNames = libs.Where(n => !string.IsNullOrEmpty(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
            };
        }

        private void Send(List<StoredNewItem> batch)
        {
            lock (_lock)
            {
                _events.AddRange(batch);
                if (_events.Count > Keep) _events.RemoveRange(0, _events.Count - Keep);
                _dirty = true;
            }
            if (!Config.NotifyNewItems) return;
            var users = _userManager.GetUserList(new UserQuery { IsDisabled = false }) ?? new User[0];
            int messages = 0;
            foreach (var user in users)
            {
                var items = batch.Select(ev => ForUser(ev, user)).Where(d => d != null).ToList();
                for (int i = 0; i < items.Count; i += MaxPerMessage)
                {
                    var msg = new NewItemsMessage { Items = items.Skip(i).Take(MaxPerMessage).ToArray() };
                    var uid = user.InternalId;
                    _ = SendAsync(uid, user.Name, msg);
                    messages++;
                }
            }
            lock (_lock)
            {
                _sent += batch.Count;
                _lastSentUtc = Iso(DateTimeOffset.UtcNow);
                var last = batch[batch.Count - 1];
                _lastItem = last.SeriesName != null ? last.SeriesName + " – " + last.Name : last.Name;
            }
            var line = string.Format(CultureInfo.InvariantCulture, "CoveHelper: New Items sent {0} item(s) ({1}) to {2} user message(s)", batch.Count, string.Join(", ", batch.Take(5).Select(b => b.Name)), messages);
            if (!_firstSendLogged) { _firstSendLogged = true; _logger.Info(line + " [first send since start]"); } else _logger.Info(line);
        }

        private async Task SendAsync(long userId, string userName, NewItemsMessage msg)
        {
            try
            {
                await _sessionManager.SendMessageToUserSessions(new[] { userId }, MessageType, msg, CancellationToken.None).ConfigureAwait(false);
                _error = null;
            }
            catch (Exception ex)
            {
                _error = "send to " + userName + " failed: " + ex.Message;
                _logger.Warn("CoveHelper: New Items: send to {0} failed: {1}", userName, ex.Message);
            }
        }

        /// <summary>GET /CoveHelper/Added: events visible to the user, newest first.</summary>
        public static NewItemDto[] Added(User user, DateTimeOffset? since, int limit)
        {
            var me = _current;
            if (me == null || user == null) return new NewItemDto[0];
            List<StoredNewItem> evs;
            lock (me._lock) evs = me._events.ToList();
            limit = Math.Max(1, Math.Min(Keep, limit));
            var result = new List<NewItemDto>();
            foreach (var ev in evs.OrderByDescending(e => e.SettledUtc))
            {
                if (since.HasValue && ev.SettledUtc <= since.Value) continue;
                var d = me.ForUser(ev, user);
                if (d == null) continue;
                result.Add(d);
                if (result.Count >= limit) break;
            }
            return result.ToArray();
        }

        // ---------- persistence ----------

        private void Load()
        {
            try
            {
                var path = StorePath;
                if (path == null || !File.Exists(path)) return;
                var s = _json.DeserializeFromFile<StoredNewItems>(path);
                if (s?.Items == null) return;
                _events = s.Items.Where(i => i?.Ids != null && i.Ids.Length > 0).OrderBy(i => i.SettledUtc).ToList();
                foreach (var e in _events) e.Keys = e.Keys ?? new string[0];
                if (_events.Count > Keep) _events.RemoveRange(0, _events.Count - Keep);
                _sent = s.Sent;
                _dedup = s.Deduplicated;
            }
            catch (Exception ex)
            {
                _error = "could not read stored events: " + ex.Message;
                _logger.Warn("CoveHelper: New Items: could not read newitems.json: {0}", ex.Message);
            }
        }

        private void Save()
        {
            try
            {
                var path = StorePath;
                if (path == null) return;
                StoredNewItems s;
                lock (_lock) { s = new StoredNewItems { Sent = _sent, Deduplicated = _dedup, Items = _events.ToArray() }; _dirty = false; }
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var tmp = path + ".tmp";
                _json.SerializeToFile(s, tmp);
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
            }
            catch (Exception ex)
            {
                _logger.Warn("CoveHelper: New Items: could not write newitems.json: {0}", ex.Message);
            }
        }

        public void Dispose()
        {
            _libraryManager.ItemAdded -= OnItemAdded;
            _libraryManager.ItemUpdated -= OnItemUpdated;
            _libraryManager.ItemRemoved -= OnItemRemoved;
            _timer?.Dispose();
            if (_dirty) Save();
            if (_current == this) _current = null;
        }
    }
}
