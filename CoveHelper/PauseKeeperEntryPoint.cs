using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Model.Session;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Logging;
using CoveHelper.Configuration;

namespace CoveHelper
{
    /// <summary>
    /// Emby 4.9/4.10: each PlaySessionInfo runs a 1 s timer and, once its LastPingTime is older than
    /// one minute, logs "has gone idle while playing" and calls OnPlaybackStopped (IsAutomated=true).
    /// Many clients stop pinging while paused. While a play session is paused we call the public
    /// PlaySessionInfo.Ping(positionTicks) every ~20 s, which only refreshes LastPingTime and restarts the
    /// automatic-progress timer (that timer does nothing for paused sessions). No playback events are
    /// emitted by this plugin.
    /// </summary>
    public class PauseKeeperEntryPoint : IServerEntryPoint
    {
        private const int TickSeconds = 20;

        private readonly ISessionManager _sessionManager;
        private readonly ILogger _logger;
        private readonly ConcurrentDictionary<string, PausedEntry> _paused =
            new ConcurrentDictionary<string, PausedEntry>(StringComparer.OrdinalIgnoreCase);
        private Timer _timer;
        private int _ticking;

        private sealed class PausedEntry
        {
            public string SessionId;
            public string PlaySessionId;
            public PlaySessionInfo PlaySession;
            public DateTimeOffset PausedSince;
            public long PingCount;
            public string UserName, DeviceName, Client, ItemName;
        }

        // ---- Live status (Dashboard → Plugins → Cove Helper) ----
        private static PauseKeeperEntryPoint _current;
        private DateTimeOffset _startedUtc;
        private long _sessionsKeptAlive, _totalPings, _playersStopped;
        private DateTimeOffset? _lastStopUtc;
        private DateTimeOffset? _lastPingUtc;

        public static StatusDto Snapshot()
        {
            var me = _current;
            if (me == null) return new StatusDto { Running = false, Enabled = Config.Enabled, MaxPauseMinutes = Config.MaxPauseMinutes, StopPlayerAtMax = Config.StopPlayerAtMax };
            var now = DateTimeOffset.UtcNow;
            return new StatusDto
            {
                Running = true,
                Enabled = Config.Enabled,
                MaxPauseMinutes = Config.MaxPauseMinutes,
                StartedUtc = me._startedUtc.ToString("o"),
                SessionsKeptAlive = Interlocked.Read(ref me._sessionsKeptAlive),
                TotalPings = Interlocked.Read(ref me._totalPings),
                PlayersStopped = Interlocked.Read(ref me._playersStopped),
                LastStopUtc = me._lastStopUtc?.ToString("o"),
                StopPlayerAtMax = Config.StopPlayerAtMax,
                LastPingUtc = me._lastPingUtc?.ToString("o"),
                Paused = me._paused.Values.Select(v => new PausedDto
                {
                    User = v.UserName, Device = v.DeviceName, Client = v.Client, Item = v.ItemName,
                    PausedMinutes = Math.Round((now - v.PausedSince).TotalMinutes, 1), Pings = v.PingCount
                }).ToArray()
            };
        }

        public PauseKeeperEntryPoint(ISessionManager sessionManager, ILogManager logManager)
        {
            _sessionManager = sessionManager;
            _logger = logManager.GetLogger("CoveHelper");
        }

        private static PluginConfiguration Config =>
            Plugin.Instance?.Configuration ?? new PluginConfiguration();

        public void Run()
        {
            _sessionManager.PlaybackStart += OnPlaybackStart;
            _sessionManager.PlaybackProgress += OnPlaybackProgress;
            _sessionManager.PlaybackStopped += OnPlaybackStopped;
            _timer = new Timer(OnTick, null, TimeSpan.FromSeconds(TickSeconds), TimeSpan.FromSeconds(TickSeconds));
            _startedUtc = DateTimeOffset.UtcNow;
            _current = this;
            _logger.Info("CoveHelper: Cove Helper v" + UpdateManager.VersionString(UpdateManager.InstalledVersion) + " Pause Keeper started (Enabled={0}, MaxPauseMinutes={1})", Config.Enabled, Config.MaxPauseMinutes);
        }

        private static string Key(string sessionId, string playSessionId) => sessionId + "|" + (playSessionId ?? string.Empty);

        private void Verbose(string message, params object[] args)
        {
            if (Config.VerboseLogging) _logger.Info("CoveHelper: " + message, args);
        }

        private void OnPlaybackStart(object sender, PlaybackProgressEventArgs e) => Track(e, "start");

        private void OnPlaybackProgress(object sender, PlaybackProgressEventArgs e) => Track(e, "progress");

        private void Track(PlaybackProgressEventArgs e, string source)
        {
            try
            {
                var sessionId = e?.Session?.Id;
                if (string.IsNullOrEmpty(sessionId)) return;
                var playSessionId = e.PlaySessionId ?? e.PlaySession?.Id;
                var key = Key(sessionId, playSessionId);

                if (e.IsPaused)
                {
                    var added = false;
                    _paused.GetOrAdd(key, _ =>
                    {
                        added = true;
                        return new PausedEntry { SessionId = sessionId, PlaySessionId = playSessionId, PlaySession = e.PlaySession, PausedSince = DateTimeOffset.UtcNow,
                                                 UserName = e.Session?.UserName, DeviceName = e.DeviceName ?? e.Session?.DeviceName,
                                                 Client = e.ClientName ?? e.Session?.Client, ItemName = e.Item?.Name };
                    });
                    if (added)
                        Verbose("paused: session {0} playSession {1} ({2}, {3}) via {4}", sessionId, playSessionId, e.DeviceName, e.ClientName, source);
                }
                else if (_paused.TryRemove(key, out var entry))
                {
                    Verbose("resumed: session {0} playSession {1} after {2:0.0} min, {3} keep-alive ping(s)",
                        sessionId, playSessionId, (DateTimeOffset.UtcNow - entry.PausedSince).TotalMinutes, entry.PingCount);
                }
            }
            catch (Exception ex)
            {
                _logger.ErrorException("CoveHelper: error handling playback event", ex);
            }
        }

        private void OnPlaybackStopped(object sender, PlaybackStopEventArgs e)
        {
            try
            {
                var sessionId = e?.Session?.Id;
                if (string.IsNullOrEmpty(sessionId)) return;
                var playSessionId = e.PlaySessionId ?? e.PlaySession?.Id;
                if (_paused.TryRemove(Key(sessionId, playSessionId), out _))
                    Verbose("stopped: session {0} playSession {1} (automated={2})", sessionId, playSessionId, e.IsAutomated);
            }
            catch (Exception ex)
            {
                _logger.ErrorException("CoveHelper: error handling playback stop", ex);
            }
        }

        private void OnTick(object state)
        {
            if (Interlocked.Exchange(ref _ticking, 1) == 1) return;
            try
            {
                if (_paused.IsEmpty) return;
                var cfg = Config;
                var sessions = _sessionManager.Sessions.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);

                foreach (var kv in _paused.ToArray())
                {
                    var entry = kv.Value;
                    if (!sessions.TryGetValue(entry.SessionId, out var session))
                    {
                        Drop(kv.Key, "session gone"); continue;
                    }
                    if (!cfg.Enabled)
                    {
                        Drop(kv.Key, "plugin disabled"); continue;
                    }
                    var playSession = entry.PlaySession
                        ?? (string.IsNullOrEmpty(entry.PlaySessionId) ? null : session.GetPlaySessionInfo(entry.PlaySessionId));
                    if (playSession == null)
                    {
                        Drop(kv.Key, "play session not found"); continue;
                    }
                    var stillPaused = playSession.PlayState?.IsPaused ?? session.PlayState?.IsPaused ?? false;
                    if (!stillPaused)
                    {
                        Drop(kv.Key, "no longer paused"); continue;
                    }
                    var pausedMinutes = (DateTimeOffset.UtcNow - entry.PausedSince).TotalMinutes;
                    if (cfg.MaxPauseMinutes > 0 && pausedMinutes > cfg.MaxPauseMinutes)
                    {
                        Drop(kv.Key, null);
                        if (cfg.StopPlayerAtMax && session.SupportsRemoteControl)
                        {
                            _logger.Info("CoveHelper: {0} on {1} ({2}) paused {3:0} min > {4}; stopping the player",
                                session.UserName, session.DeviceName, session.Client, pausedMinutes, cfg.MaxPauseMinutes);
                            var sid = session.Id;
                            var msg = cfg.ShowStopMessage && !string.IsNullOrWhiteSpace(cfg.StopMessage) ? cfg.StopMessage : null;
                            _ = Task.Run(() => StopPlayerAsync(sid, msg));
                        }
                        else
                        {
                            _logger.Info("CoveHelper: session {0} paused {1:0} min > MaxPauseMinutes {2}; letting Emby end it{3}",
                                entry.SessionId, pausedMinutes, cfg.MaxPauseMinutes,
                                cfg.StopPlayerAtMax ? " (the app does not accept remote control)" : "");
                        }
                        continue;
                    }

                    var position = playSession.PlayState?.PositionTicks ?? session.PlayState?.PositionTicks ?? 0;
                    playSession.Ping(position);
                    entry.PingCount++;
                    Interlocked.Increment(ref _totalPings);
                    _lastPingUtc = DateTimeOffset.UtcNow;
                    if (entry.PingCount == 1) Interlocked.Increment(ref _sessionsKeptAlive);
                    if (entry.PingCount == 1)
                        _logger.Info("CoveHelper: keeping paused session alive: {0} on {1} ({2}), playSession {3}",
                            session.UserName, session.DeviceName, session.Client, entry.PlaySessionId);
                    else
                        Verbose("ping #{0} session {1} playSession {2}, paused {3:0.0} min",
                            entry.PingCount, entry.SessionId, entry.PlaySessionId, pausedMinutes);
                }
            }
            catch (Exception ex)
            {
                _logger.ErrorException("CoveHelper: error in keep-alive tick", ex);
            }
            finally
            {
                Interlocked.Exchange(ref _ticking, 0);
            }
        }

        /// <summary>Optional on-screen message, then the remote Stop command (as Dashboard → session → Stop).</summary>
        private async Task StopPlayerAsync(string sessionId, string message)
        {
            try
            {
                if (message != null)
                {
                    await Send(c => _sessionManager.SendMessageCommand(c, sessionId,
                        new MessageCommand { Header = "Pause Keeper", Text = message, TimeoutMs = 8000 }, CancellationToken.None), sessionId);
                    await Task.Delay(TimeSpan.FromSeconds(5));
                }
                await Send(c => _sessionManager.SendPlaystateCommand(c, sessionId,
                    new PlaystateRequest { Command = PlaystateCommand.Stop }, CancellationToken.None), sessionId);
                Interlocked.Increment(ref _playersStopped);
                _lastStopUtc = DateTimeOffset.UtcNow;
            }
            catch (Exception ex)
            {
                _logger.ErrorException("CoveHelper: could not stop the player of session " + sessionId, ex);
            }
        }

        /// <summary>Sent as the server: Emby 4.10.2 skips the controlling-session check when it is null.</summary>
        private static Task Send(Func<string, Task> send, string sessionId) => send(null);

        private void Drop(string key, string reason)
        {
            if (_paused.TryRemove(key, out var entry) && reason != null)
                Verbose("untracking session {0} playSession {1}: {2}", entry.SessionId, entry.PlaySessionId, reason);
        }

        public void Dispose()
        {
            _sessionManager.PlaybackStart -= OnPlaybackStart;
            _sessionManager.PlaybackProgress -= OnPlaybackProgress;
            _sessionManager.PlaybackStopped -= OnPlaybackStopped;
            _timer?.Dispose();
            _timer = null;
            _paused.Clear();
        }
    }
}
