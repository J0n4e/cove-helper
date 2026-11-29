using System;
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
        public long ResumePointsKept { get; set; }
        public string LastResumeKeptUtc { get; set; }
        public string LastItem { get; set; }
        public string Error { get; set; }
    }

    /// <summary>
    /// Emby 4.10.2 (SessionManager.OnPlaybackStopped → UserDataManager.UpdatePlayState) sets
    /// PlaybackPositionTicks = 0 when position/runtime is below the library's MinResumePct, saves the user data
    /// (reason PlaybackFinished) and only then queues the PlaybackStopped event. The Resume list
    /// (/Users/{id}/Items/Resume) is "UserDatas.playbackPositionTicks > 0", so such items never appear in
    /// Continue Watching. We write the reported position back through the public IUserDataManager.
    /// Played / PlayCount / LastPlayedDate are left untouched (LastPlayedDate was already set at playback start).
    /// </summary>
    public class ResumeKeeper : IServerEntryPoint
    {
        private const double MaxFraction = 0.90;
        private static ResumeKeeper _current;

        private readonly ISessionManager _sessionManager;
        private readonly IUserDataManager _userDataManager;
        private readonly ILogger _logger;
        private long _kept;
        private DateTimeOffset? _lastKept;
        private string _lastItem, _error;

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
                ResumePointsKept = me == null ? 0 : Interlocked.Read(ref me._kept),
                LastResumeKeptUtc = me?._lastKept?.ToString("o"),
                LastItem = me?._lastItem,
                Error = me?._error
            };
        }

        public void Run()
        {
            _sessionManager.PlaybackStopped += OnPlaybackStopped;
            _current = this;
            _logger.Info("CoveHelper: Resume Keeper started (KeepShortResume={0}, MinResumeSeconds={1})", Config.KeepShortResume, Config.MinResumeSeconds);
        }

        private void OnPlaybackStopped(object sender, PlaybackStopEventArgs e)
        {
            try
            {
                var cfg = Config;
                if (!cfg.KeepShortResume || e == null || e.PlayedToCompletion) return;
                if (!(e.Item is Video video)) return;               // Movie, Episode, Video (incl. music videos)
                if (video.ExtraType.HasValue) return;                // trailers, samples, theme videos
                var position = e.PlaybackPositionTicks ?? 0;
                var runtime = video.RunTimeTicks ?? 0;
                if (position <= 0 || runtime <= 0) return;
                if (TimeSpan.FromTicks(position).TotalSeconds < Math.Max(1, cfg.MinResumeSeconds)) return;
                if (position >= runtime * MaxFraction) return;
                var users = e.Users?.ToArray();
                if (users == null || users.Length == 0) return;
                _ = Task.Run(() => KeepAsync(video, users, position));
            }
            catch (Exception ex)
            {
                _logger.ErrorException("CoveHelper: Resume Keeper error handling playback stop", ex);
            }
        }

        private async Task KeepAsync(Video item, User[] users, long position)
        {
            // Emby saved the user data before raising the event; wait a little so any follow-up report settles.
            await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            foreach (var user in users)
            {
                try
                {
                    var data = _userDataManager.GetUserData(user, item);
                    if (data == null) continue;
                    if (data.Played) continue;                       // Emby marked it played: leave it alone
                    if (data.PlaybackPositionTicks > 0) continue;    // Emby kept a resume point (or a new one was reported)
                    data.PlaybackPositionTicks = position;
                    data.PlaystateLastModified = DateTimeOffset.UtcNow;
                    // PlaybackFinished (the same reason Emby used for this stop) so Emby pushes UserDataChanged to
                    // the user's devices; PlaybackProgress is ignored by Emby's UserDataChangeNotifier.
                    _userDataManager.SaveUserData(user, item, data, UserDataSaveReason.PlaybackFinished, CancellationToken.None);
                    Interlocked.Increment(ref _kept);
                    _lastKept = DateTimeOffset.UtcNow;
                    _lastItem = item.Name;
                    _error = null;
                    _logger.Info("CoveHelper: kept resume point {0} for {1} on \"{2}\" (Emby cleared it: below the library's min resume %)",
                        TimeSpan.FromTicks(position).ToString(@"h\:mm\:ss"), user.Name, item.Name);
                }
                catch (Exception ex)
                {
                    _error = ex.Message;
                    _logger.ErrorException("CoveHelper: could not keep resume point for " + item.Name, ex);
                }
            }
        }

        public void Dispose()
        {
            _sessionManager.PlaybackStopped -= OnPlaybackStopped;
            if (_current == this) _current = null;
        }
    }
}
