using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Logging;
using CoveHelper.Configuration;

namespace CoveHelper
{
    public class ResumeKeeperStatusDto
    {
        public bool Enabled { get; set; }
        public bool Running { get; set; }
        public int MinResumeSeconds { get; set; }
        public bool KeepResumeForPlayed { get; set; }
        public long ResumePointsKept { get; set; }
        public string LastResumeKeptUtc { get; set; }
        public string LastItem { get; set; }
        public string LastSkippedUtc { get; set; }
        public string LastSkippedItem { get; set; }
        public string LastSkippedReason { get; set; }
        public string Error { get; set; }
    }

    /// <summary>
    /// Emby 4.10.2: UserDataManager.UpdatePlayState sets PlaybackPositionTicks = 0 when position/runtime is below the
    /// library's MinResumePct — on EVERY progress report (save reason PlaybackProgress) and on the stop report
    /// (PlaybackFinished). The Resume list is "playbackPositionTicks > 0", so short watches vanish from Continue Watching.
    ///
    /// SessionManager.OnPlaybackStopped only resolves the item (and only saves user data) when the stop's PlaySessionId
    /// still maps to a live PlaySessionInfo of the session; otherwise PlaybackStopEventArgs.Item is null (earlier
    /// versions of this keeper then returned silently). So we:
    ///  1. remember the last reported position per (user,item) from PlaybackStart/PlaybackProgress;
    ///  2. on PlaybackStopped use the event position, else the remembered one; resolve a missing item via the PlaySessionId;
    ///  3. also watch IUserDataManager.UserDataSaved: a zeroed, unplayed Video save with a recent remembered position
    ///     schedules a keep once that item is no longer playing;
    ///  4. re-check 5 s and 30 s after writing and rewrite once if Emby zeroed it again.
    /// Played / PlayCount / LastPlayedDate are never touched. With KeepResumeForPlayed, already-played items (rewatch)
    /// also get the position; Emby's Resume query (IsResumable, IsPlayed unset) filters only playbackPositionTicks > 0.
    /// </summary>
    public class ResumeKeeper : IServerEntryPoint
    {
        private const double MaxFraction = 0.90;
        private static readonly TimeSpan TrackWindow = TimeSpan.FromMinutes(10);
        private static ResumeKeeper _current;
        [ThreadStatic] private static bool _ourSave;

        private sealed class Track
        {
            public long Position;
            public DateTimeOffset Utc;
        }

        private readonly ISessionManager _sessionManager;
        private readonly IUserDataManager _userDataManager;
        private readonly ILogger _logger;
        private readonly ConcurrentDictionary<string, Track> _tracks = new ConcurrentDictionary<string, Track>();
        private readonly ConcurrentDictionary<string, Video> _playSessionItems = new ConcurrentDictionary<string, Video>();
        private readonly ConcurrentDictionary<string, byte> _pending = new ConcurrentDictionary<string, byte>();
        private long _kept;
        private DateTimeOffset? _lastKept, _lastSkipped;
        private string _lastItem, _error, _lastSkippedItem, _lastSkippedReason;

        public ResumeKeeper(ISessionManager sessionManager, IUserDataManager userDataManager, ILogManager logManager)
        {
            _sessionManager = sessionManager;
            _userDataManager = userDataManager;
            _logger = logManager.GetLogger("CoveHelper");
        }

        private static PluginConfiguration Config => Plugin.Instance?.Configuration ?? new PluginConfiguration();

        public static ResumeKeeperStatusDto Snapshot()
        {
            var cfg = Config;
            var me = _current;
            return new ResumeKeeperStatusDto
            {
                Enabled = cfg.KeepShortResume,
                Running = me != null,
                MinResumeSeconds = cfg.MinResumeSeconds,
                KeepResumeForPlayed = cfg.KeepResumeForPlayed,
                ResumePointsKept = me == null ? 0 : Interlocked.Read(ref me._kept),
                LastResumeKeptUtc = me?._lastKept?.ToString("o"),
                LastItem = me?._lastItem,
                LastSkippedUtc = me?._lastSkipped?.ToString("o"),
                LastSkippedItem = me?._lastSkippedItem,
                LastSkippedReason = me?._lastSkippedReason,
                Error = me?._error
            };
        }

        public void Run()
        {
            _sessionManager.PlaybackStart += OnPlaybackProgress;
            _sessionManager.PlaybackProgress += OnPlaybackProgress;
            _sessionManager.PlaybackStopped += OnPlaybackStopped;
            _userDataManager.UserDataSaved += OnUserDataSaved;
            _current = this;
            _logger.Info("CoveHelper: Resume Keeper started (KeepShortResume={0}, MinResumeSeconds={1})", Config.KeepShortResume, Config.MinResumeSeconds);
        }

        private static string Key(User u, BaseItem i) => u.InternalId.ToString(CultureInfo.InvariantCulture) + ":" + i.InternalId.ToString(CultureInfo.InvariantCulture);

        internal static string Clock(long ticks)
        {
            var t = TimeSpan.FromTicks(ticks);
            return ((int)t.TotalMinutes).ToString("00", CultureInfo.InvariantCulture) + ":" + t.Seconds.ToString("00", CultureInfo.InvariantCulture);
        }

        private void Skip(string name, string reason)
        {
            name = string.IsNullOrEmpty(name) ? "(unknown item)" : name;
            _lastSkipped = DateTimeOffset.UtcNow;
            _lastSkippedItem = name;
            _lastSkippedReason = reason;
            _logger.Info("CoveHelper: Resume Keeper skipped {0}: {1}", name, reason);
        }

        /// <summary>Rule check; null = keep, else the skip reason.</summary>
        internal static string CheckRules(Video video, long position, PluginConfiguration cfg)
        {
            if (video.ExtraType.HasValue) return "extra (" + video.ExtraType.Value + ")";
            var runtime = video.RunTimeTicks ?? 0;
            if (runtime <= 0) return "unknown runtime";
            if (position <= 0) return "no position reported";
            var min = Math.Max(1, cfg.MinResumeSeconds);
            if (TimeSpan.FromTicks(position).TotalSeconds < min) return "position " + Clock(position) + " below MinResumeSeconds " + min;
            if (position >= runtime * MaxFraction) return "position " + Clock(position) + " near the end (>= 90 %)";
            return null;
        }

        private void OnPlaybackProgress(object sender, PlaybackProgressEventArgs e)
        {
            try
            {
                if (e == null || !(e.Item is Video video)) return;
                if (!string.IsNullOrEmpty(e.PlaySessionId)) _playSessionItems[e.PlaySessionId] = video;
                var pos = e.PlaybackPositionTicks;
                if (!pos.HasValue || pos.Value <= 0 || e.Users == null) return;
                var now = DateTimeOffset.UtcNow;
                foreach (var u in e.Users)
                    if (u != null) _tracks[Key(u, video)] = new Track { Position = pos.Value, Utc = now };
                if (_tracks.Count > 500 || _playSessionItems.Count > 200) Prune();
            }
            catch (Exception ex)
            {
                _logger.ErrorException("CoveHelper: Resume Keeper error tracking progress", ex);
            }
        }

        private void Prune()
        {
            var cutoff = DateTimeOffset.UtcNow - TimeSpan.FromHours(6);
            foreach (var kv in _tracks.Where(kv => kv.Value.Utc < cutoff).ToList()) _tracks.TryRemove(kv.Key, out _);
            if (_playSessionItems.Count > 200) _playSessionItems.Clear();
        }

        private Track Recent(User u, BaseItem item)
        {
            if (u == null || item == null) return null;
            return _tracks.TryGetValue(Key(u, item), out var t) && DateTimeOffset.UtcNow - t.Utc <= TrackWindow ? t : null;
        }

        private void OnPlaybackStopped(object sender, PlaybackStopEventArgs e)
        {
            string name = null;
            try
            {
                var cfg = Config;
                if (!cfg.KeepShortResume || e == null) return;
                var item = e.Item;
                Video fromPs = null;
                if (!string.IsNullOrEmpty(e.PlaySessionId)) _playSessionItems.TryRemove(e.PlaySessionId, out fromPs);
                if (item == null) item = fromPs;
                name = item?.Name ?? e.MediaInfo?.Name;
                if (item == null) { Skip(name, "stop report without a known item (PlaySessionId " + (e.PlaySessionId ?? "none") + ")"); return; }
                if (!(item is Video video)) return;                        // audio/books: not ours, no log spam
                if (e.PlayedToCompletion) { Skip(name, "Emby marked it played (played to completion)"); return; }
                var users = e.Users?.Where(u => u != null).ToArray();
                if (users == null || users.Length == 0) { Skip(name, "no user on the session"); return; }
                foreach (var user in users)
                {
                    var pos = e.PlaybackPositionTicks ?? 0;
                    var src = "stop report";
                    if (pos <= 0) { var t = Recent(user, video); if (t != null) { pos = t.Position; src = "last progress"; } }
                    var reason = CheckRules(video, pos, cfg);
                    if (reason != null) { Skip(name, reason); continue; }
                    ScheduleKeep(user, video, pos, src, TimeSpan.FromSeconds(2));
                }
            }
            catch (Exception ex)
            {
                _error = ex.Message;
                _logger.ErrorException("CoveHelper: Resume Keeper error handling playback stop of " + (name ?? "?"), ex);
            }
        }

        private void OnUserDataSaved(object sender, UserDataSaveEventArgs e)
        {
            try
            {
                if (_ourSave || e == null || !Config.KeepShortResume) return;
                if (e.SaveReason != UserDataSaveReason.PlaybackFinished && e.SaveReason != UserDataSaveReason.PlaybackProgress) return;
                if (!(e.Item is Video video) || e.User == null || e.UserData == null) return;
                if (e.UserData.PlaybackPositionTicks > 0) return;
                if (e.UserData.Played && !Config.KeepResumeForPlayed) return;
                var t = Recent(e.User, video);
                if (t == null || CheckRules(video, t.Position, Config) != null) return;
                // During playback every progress save zeroes it; ScheduleKeep waits until the item is no longer playing.
                ScheduleKeep(e.User, video, t.Position, "last progress",
                    TimeSpan.FromSeconds(e.SaveReason == UserDataSaveReason.PlaybackFinished ? 2 : 15));
            }
            catch (Exception ex)
            {
                _logger.ErrorException("CoveHelper: Resume Keeper error in UserDataSaved", ex);
            }
        }

        private bool IsPlaying(User user, BaseItem item)
        {
            try
            {
                var internalId = item.InternalId.ToString(CultureInfo.InvariantCulture);
                var guid = item.Id.ToString("N");
                foreach (var s in _sessionManager.Sessions)
                {
                    if (s == null || s.UserInternalId != user.InternalId) continue;
                    var full = s.FullNowPlayingItem;
                    if (full != null && full.InternalId == item.InternalId) return true;
                    var id = s.NowPlayingItem?.Id;
                    if (id != null && (id == internalId || string.Equals(id.Replace("-", ""), guid, StringComparison.OrdinalIgnoreCase))) return true;
                }
            }
            catch { }
            return false;
        }

        private void ScheduleKeep(User user, Video item, long position, string source, TimeSpan delay)
        {
            var key = Key(user, item);
            if (!_pending.TryAdd(key, 0)) return;   // one keeper per (user,item) at a time
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(delay).ConfigureAwait(false);
                    // still playing (pause, progress saves)? wait until it stopped (max ~6 h)
                    for (var i = 0; i < 1440 && IsPlaying(user, item); i++)
                        await Task.Delay(TimeSpan.FromSeconds(15)).ConfigureAwait(false);
                    if (source == "last progress")
                    {
                        var t = Recent(user, item);
                        if (t != null && t.Position > 0) position = t.Position;
                        var reason = CheckRules(item, position, Config);
                        if (reason != null) { Skip(item.Name, reason); return; }
                    }
                    if (!Write(user, item, position, source, true)) return;
                    await Task.Delay(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                    if (Recheck(user, item, position)) return;   // rewrite once at most
                    await Task.Delay(TimeSpan.FromSeconds(25)).ConfigureAwait(false);
                    Recheck(user, item, position);
                }
                catch (Exception ex)
                {
                    _error = ex.Message;
                    _logger.ErrorException("CoveHelper: could not keep resume point for " + item.Name, ex);
                }
                finally { _pending.TryRemove(key, out _); }
            });
        }

        /// <returns>true when written.</returns>
        private bool Write(User user, Video item, long position, string source, bool first)
        {
            var data = _userDataManager.GetUserData(user, item);
            if (data == null) { Skip(item.Name, "no user data"); return false; }
            var rewatch = data.Played;
            if (rewatch && !Config.KeepResumeForPlayed) { Skip(item.Name, "already watched (rewatch keeping off)"); return false; }
            if (data.PlaybackPositionTicks > 0)
            {
                if (first) Skip(item.Name, "Emby already kept a resume point (" + Clock(data.PlaybackPositionTicks) + ")");
                return false;
            }
            // Only the position is written; Played / PlayCount / LastPlayedDate stay as they are (rewatch keeps "watched").
            data.PlaybackPositionTicks = position;
            data.PlaystateLastModified = DateTimeOffset.UtcNow;
            _ourSave = true;
            try
            {
                // PlaybackFinished so Emby pushes UserDataChanged to devices (PlaybackProgress is ignored by the notifier).
                _userDataManager.SaveUserData(user, item, data, UserDataSaveReason.PlaybackFinished, CancellationToken.None);
            }
            finally { _ourSave = false; }
            if (first) Interlocked.Increment(ref _kept);
            _lastKept = DateTimeOffset.UtcNow;
            _lastItem = item.Name;
            _error = null;
            _logger.Info("CoveHelper: Resume Keeper kept {0} at {1} for {2}{3}{4}", item.Name, Clock(position), user.Name,
                rewatch ? " (rewatch)" : "", first ? " (from " + source + ")" : " (rewritten: Emby zeroed it again)");
            return true;
        }

        private bool Recheck(User user, Video item, long position)
        {
            var data = _userDataManager.GetUserData(user, item);
            if (data == null || data.PlaybackPositionTicks > 0) return false;
            if (data.Played && !Config.KeepResumeForPlayed) return false;
            if (IsPlaying(user, item)) return false;   // a new playback started; its own stop is handled separately
            return Write(user, item, position, "recheck", false);
        }

        public void Dispose()
        {
            _sessionManager.PlaybackStart -= OnPlaybackProgress;
            _sessionManager.PlaybackProgress -= OnPlaybackProgress;
            _sessionManager.PlaybackStopped -= OnPlaybackStopped;
            _userDataManager.UserDataSaved -= OnUserDataSaved;
            if (_current == this) _current = null;
        }
    }
}
