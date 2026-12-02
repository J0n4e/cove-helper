using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Querying;
using MediaBrowser.Model.Serialization;
using MediaBrowser.Model.Session;
using CoveHelper.Configuration;

namespace CoveHelper
{
    public class ServerSwitchStatusDto
    {
        public bool Enabled { get; set; }
        public bool Running { get; set; }
        public string Deadline { get; set; }
        public string DeadlineText { get; set; }
        public int? DaysLeft { get; set; }
        /// <summary>null = sending today; else "off", "Set a deadline", "deadline passed".</summary>
        public string Inactive { get; set; }
        public int SentToday { get; set; }
        public string Frequency { get; set; }
        public string Display { get; set; }
        /// <summary>SwitchNewServer as rendered for {newServer} (SettingsSchema 9).</summary>
        public string NewServer { get; set; }
        public long SentTotal { get; set; }
        public int UsersStillOnEmby { get; set; }
        public string LastSentUtc { get; set; }
        public string LastSentTo { get; set; }
        public string LastSkippedUtc { get; set; }
        public string LastSkippedReason { get; set; }
        public string Error { get; set; }
    }

    public class ServerSwitchInfoDto
    {
        public bool Enabled { get; set; }
        public string Deadline { get; set; }
        /// <summary>"EveryPlay" or "OncePerDay" (SettingsSchema 8).</summary>
        public string Frequency { get; set; }
        /// <summary>"UntilClosed" or "Timed" (SettingsSchema 8).</summary>
        public string Display { get; set; }
        /// <summary>SwitchNewServer as rendered for {newServer} (SettingsSchema 9).</summary>
        public string NewServer { get; set; }
    }

    public class SwitchTestResultDto
    {
        public int Sent { get; set; }
        public string[] Sessions { get; set; } = new string[0];
        public string Reason { get; set; }
    }

    public class StoredSwitchState
    {
        public long SentTotal { get; set; }
        public string LastSentUtc { get; set; }
        public string LastSentTo { get; set; }
        public SwitchSentEntry[] Sent { get; set; }
        public string CountDate { get; set; }
        public int CountToday { get; set; }
    }

    /// <summary>
    /// Server switch notice: an on-screen message (ISessionManager.SendMessageCommand → GeneralCommand "DisplayMessage",
    /// sent as the server with controllingSessionId = null) at playback start and/or end, announcing the date Emby is
    /// switched off. Never to admins or excluded users; on every play (same session+item start deduped for 2 min) or at most
    /// once per user, type and server-local day (SwitchFrequency); only before
    /// or on the deadline day.
    /// </summary>
    public class ServerSwitch : IServerEntryPoint
    {
        private static ServerSwitch _current;
        private readonly ISessionManager _sessionManager;
        private readonly IUserManager _userManager;
        private readonly IJsonSerializer _json;
        private readonly ILogger _logger;
        private readonly object _lock = new object();
        private readonly ConcurrentDictionary<string, DateTimeOffset> _starts = new ConcurrentDictionary<string, DateTimeOffset>();
        private List<SwitchSentEntry> _sent = new List<SwitchSentEntry>();
        private readonly Dictionary<string, DateTime> _recentStarts = new Dictionary<string, DateTime>();
        private long _sentTotal;
        private string _countDate;
        private int _countToday;
        private string _lastSentUtc, _lastSentTo, _lastSkippedUtc, _lastSkippedReason, _error;

        public ServerSwitch(ISessionManager sessionManager, IUserManager userManager, IJsonSerializer json, ILogManager logManager)
        {
            _sessionManager = sessionManager;
            _userManager = userManager;
            _json = json;
            _logger = logManager.GetLogger("CoveHelper");
        }

        private static PluginConfiguration Config => Plugin.Instance?.Configuration ?? new PluginConfiguration();
        private static readonly PluginConfiguration Defaults = new PluginConfiguration();
        private static string Or(string v, string d) => string.IsNullOrWhiteSpace(v) ? d : v;
        private static string StartHeader(PluginConfiguration c) => Or(c.SwitchStartHeader, Defaults.SwitchStartHeader);
        private static string StartText(PluginConfiguration c) => Or(c.SwitchStartText, Defaults.SwitchStartText);
        private static string EndHeader(PluginConfiguration c) => Or(c.SwitchEndHeader, Defaults.SwitchEndHeader);
        private static string EndText(PluginConfiguration c) => Or(c.SwitchEndText, Defaults.SwitchEndText);
        private static DateTime Today => DateTime.Now.Date;

        private static string StorePath
        {
            get
            {
                var dir = Plugin.Instance?.DataFolderPath;
                return string.IsNullOrEmpty(dir) ? null : Path.Combine(dir, "serverswitch.json");
            }
        }

        public void Run()
        {
            Load();
            _sessionManager.PlaybackStart += OnPlaybackStart;
            _sessionManager.PlaybackStopped += OnPlaybackStopped;
            _current = this;
            var cfg = Config;
            _logger.Info("CoveHelper: Server switch notice started (Enabled={0}, Deadline={1}, Frequency={2}, Display={3})", cfg.SwitchNoticeEnabled, string.IsNullOrEmpty(cfg.SwitchDeadline) ? "none" : cfg.SwitchDeadline,
                ServerSwitchLogic.NormalizeFrequency(cfg.SwitchFrequency), ServerSwitchLogic.NormalizeDisplay(cfg.SwitchDisplay));
        }

        public void Dispose()
        {
            _sessionManager.PlaybackStart -= OnPlaybackStart;
            _sessionManager.PlaybackStopped -= OnPlaybackStopped;
            if (_current == this) _current = null;
        }

        private static string PlayKey(PlaybackProgressEventArgs e) =>
            (e.Session?.Id ?? e.DeviceId ?? "") + "|" + (e.PlaySessionId ?? e.Item?.InternalId.ToString() ?? "");

        private void OnPlaybackStart(object sender, PlaybackProgressEventArgs e)
        {
            try
            {
                if (e == null) return;
                _starts[PlayKey(e)] = DateTimeOffset.UtcNow;
                if (_starts.Count > 500) foreach (var k in _starts.Where(x => x.Value < DateTimeOffset.UtcNow.AddDays(-1)).Select(x => x.Key).ToList()) _starts.TryRemove(k, out _);
                var cfg = Config;
                if (!cfg.SwitchNoticeEnabled) return;
                if (!cfg.SwitchOnStart) return;
                var session = e.Session;
                Task.Run(async () =>
                {
                    await Task.Delay(3000).ConfigureAwait(false);
                    await Consider(ServerSwitchLogic.Start, e, session).ConfigureAwait(false);
                });
            }
            catch (Exception ex) { Fail(ex); }
        }

        private void OnPlaybackStopped(object sender, PlaybackStopEventArgs e)
        {
            try
            {
                if (e == null) return;
                TimeSpan? played = null;
                if (_starts.TryRemove(PlayKey(e), out var started)) played = DateTimeOffset.UtcNow - started;
                var cfg = Config;
                if (!cfg.SwitchNoticeEnabled || !cfg.SwitchOnEnd) return;
                if (ServerSwitchLogic.IsShortPlay(played))
                {
                    Skip(ServerSwitchLogic.End, UserName(e), "short play (" + (int)played.Value.TotalSeconds + " s)");
                    return;
                }
                var session = e.Session;
                Task.Run(() => Consider(ServerSwitchLogic.End, e, session));
            }
            catch (Exception ex) { Fail(ex); }
        }

        private static string UserName(PlaybackProgressEventArgs e) => e.Users?.FirstOrDefault()?.Name ?? e.Session?.UserName ?? "(unknown user)";

        private User SessionUser(PlaybackProgressEventArgs e, SessionInfo session)
        {
            var u = e.Users?.FirstOrDefault(x => x != null);
            if (u != null) return u;
            if (session != null && session.UserInternalId != 0) return _userManager.GetUserById(session.UserInternalId);
            return null;
        }

        private async Task Consider(string type, PlaybackProgressEventArgs e, SessionInfo session)
        {
            try
            {
                var cfg = Config;
                var today = Today;
                var who = UserName(e);
                var inactive = ServerSwitchLogic.InactiveReason(cfg.SwitchNoticeEnabled, cfg.SwitchDeadline, today);
                if (inactive != null) { Skip(type, who, inactive); return; }
                ServerSwitchLogic.TryParseDeadline(cfg.SwitchDeadline, out var deadline);
                var user = SessionUser(e, session);
                if (user == null) { Skip(type, who, "no user"); return; }
                if (session == null) { Skip(type, who, "no session"); return; }
                var userId = user.Id.ToString("N");
                var reason = ServerSwitchLogic.RecipientReason(
                    user.Policy?.IsAdministrator == true,
                    ServerSwitchLogic.IsExcluded(cfg.SwitchExcludedUserIds, userId, user.InternalId.ToString()),
                    session.SupportsCommand(GeneralCommandType.DisplayMessage));
                if (reason != null) { Skip(type, user.Name, reason + " (" + session.Client + ")"); return; }
                lock (_lock)
                {
                    reason = ServerSwitchLogic.FrequencyReason(cfg.SwitchFrequency, _sent, userId, type, today,
                        _recentStarts, session.Id, e.Item?.InternalId.ToString() ?? e.MediaSourceId, DateTime.UtcNow);
                    if (reason == null) ServerSwitchLogic.MarkSent(_sent, userId, type, today);
                }
                if (reason != null) { Skip(type, user.Name, reason); return; }
                var header = type == ServerSwitchLogic.Start ? StartHeader(cfg) : EndHeader(cfg);
                var text = type == ServerSwitchLogic.Start ? StartText(cfg) : EndText(cfg);
                await SendAsync(session, ServerSwitchLogic.Render(header, deadline, today, cfg.SwitchNewServer), ServerSwitchLogic.Render(text, deadline, today, cfg.SwitchNewServer), cfg).ConfigureAwait(false);
                var to = user.Name + " on " + session.Client + (string.IsNullOrEmpty(session.DeviceName) ? "" : " (" + session.DeviceName + ")");
                lock (_lock)
                {
                    _sentTotal++;
                    var day = ServerSwitchLogic.Day(today);
                    if (_countDate != day) { _countDate = day; _countToday = 0; }
                    _countToday++;
                    _lastSentUtc = DateTimeOffset.UtcNow.ToString("o");
                    _lastSentTo = to;
                }
                _error = null;
                _logger.Info("CoveHelper: Server switch notice ({0}) sent to {1} on {2}", type, user.Name, session.Client);
                Save();
            }
            catch (Exception ex) { Fail(ex); }
        }

        private Task SendAsync(SessionInfo session, string header, string text, PluginConfiguration cfg)
        {
            // TimeoutMs null: Emby web (4.10 modules/common/input/api.js displayMessage) shows alert.js — a box with a
            // "Got it" button that stays until closed. With TimeoutMs it shows toast.js, which ignores the value (~3 s, toast.css).
            var timeout = ServerSwitchLogic.TimeoutMs(cfg.SwitchDisplay, cfg.SwitchTimeoutSeconds);
            // Sent as the server: 4.10.2 SessionManager.SendGeneralCommand skips AssertCanControl when controllingSessionId is null.
            return _sessionManager.SendMessageCommand(null, session.Id,
                new MessageCommand { Header = header, Text = text, TimeoutMs = timeout }, CancellationToken.None);
        }

        private void Skip(string type, string who, string reason)
        {
            if (reason == "off") return;
            _lastSkippedUtc = DateTimeOffset.UtcNow.ToString("o");
            _lastSkippedReason = type + " · " + who + ": " + reason;
            if (reason == "deadline passed" || reason == "Set a deadline") return; // status only: would log on every play
            _logger.Info("CoveHelper: Server switch notice ({0}) skipped {1}: {2}", type, who, reason);
        }

        private void Fail(Exception ex)
        {
            _error = ex.Message;
            _logger.ErrorException("CoveHelper: Server switch notice error", ex);
        }

        // ---------- test ----------

        public static async Task<SwitchTestResultDto> TestAsync(User caller)
        {
            var me = _current;
            if (me == null) return new SwitchTestResultDto { Reason = "Server switch notice is not running — restart the server." };
            if (caller == null) return new SwitchTestResultDto { Reason = "Unknown caller." };
            var cfg = Config;
            if (!ServerSwitchLogic.TryParseDeadline(cfg.SwitchDeadline, out var deadline))
                return new SwitchTestResultDto { Reason = "Set a deadline (and save) first." };
            var today = Today;
            var header = ServerSwitchLogic.Render(StartHeader(cfg), deadline, today, cfg.SwitchNewServer);
            var text = ServerSwitchLogic.Render(StartText(cfg), deadline, today, cfg.SwitchNewServer);
            var names = new List<string>();
            var sessions = me._sessionManager.Sessions
                .Where(s => s != null && s.UserInternalId == caller.InternalId && s.IsActive)
                .ToList();
            foreach (var s in sessions.Where(s => s.SupportsCommand(GeneralCommandType.DisplayMessage)))
            {
                try
                {
                    await me.SendAsync(s, header, text, cfg).ConfigureAwait(false);
                    names.Add(s.Client + (string.IsNullOrEmpty(s.DeviceName) ? "" : " / " + s.DeviceName));
                }
                catch (Exception ex)
                {
                    me._logger.Warn("CoveHelper: Server switch test to {0} failed: {1}", s.Client, ex.Message);
                }
            }
            me._logger.Info("CoveHelper: Server switch notice (test) sent to {0} on {1} session(s)", caller.Name, names.Count);
            return new SwitchTestResultDto
            {
                Sent = names.Count,
                Sessions = names.ToArray(),
                Reason = names.Count > 0 ? null : (sessions.Count == 0 ? "No active session of yours found." : "None of your " + sessions.Count + " session(s) supports on-screen messages.")
            };
        }

        // ---------- status ----------

        public static ServerSwitchInfoDto Info()
        {
            var cfg = Config;
            return new ServerSwitchInfoDto
            {
                Enabled = cfg.SwitchNoticeEnabled,
                Deadline = string.IsNullOrEmpty(cfg.SwitchDeadline) ? null : cfg.SwitchDeadline,
                Frequency = ServerSwitchLogic.NormalizeFrequency(cfg.SwitchFrequency),
                Display = ServerSwitchLogic.NormalizeDisplay(cfg.SwitchDisplay),
                NewServer = ServerSwitchLogic.NewServerText(cfg.SwitchNewServer)
            };
        }

        public static ServerSwitchStatusDto Snapshot()
        {
            var cfg = Config;
            var me = _current;
            var today = Today;
            var dto = new ServerSwitchStatusDto
            {
                Enabled = cfg.SwitchNoticeEnabled,
                Running = me != null,
                Deadline = string.IsNullOrEmpty(cfg.SwitchDeadline) ? null : cfg.SwitchDeadline,
                Frequency = ServerSwitchLogic.NormalizeFrequency(cfg.SwitchFrequency),
                Display = ServerSwitchLogic.NormalizeDisplay(cfg.SwitchDisplay),
                NewServer = ServerSwitchLogic.NewServerText(cfg.SwitchNewServer),
                Inactive = ServerSwitchLogic.InactiveReason(cfg.SwitchNoticeEnabled, cfg.SwitchDeadline, today)
            };
            if (ServerSwitchLogic.TryParseDeadline(cfg.SwitchDeadline, out var d))
            {
                dto.DeadlineText = ServerSwitchLogic.FormatDate(d);
                dto.DaysLeft = ServerSwitchLogic.DaysLeft(today, d);
            }
            if (me == null) return dto;
            lock (me._lock)
            {
                dto.SentToday = me._countDate == ServerSwitchLogic.Day(today) ? me._countToday : 0;
                dto.SentTotal = me._sentTotal;
                dto.LastSentUtc = me._lastSentUtc;
                dto.LastSentTo = me._lastSentTo;
            }
            dto.LastSkippedUtc = me._lastSkippedUtc;
            dto.LastSkippedReason = me._lastSkippedReason;
            dto.Error = me._error;
            try
            {
                dto.UsersStillOnEmby = (me._userManager.GetUserList(new UserQuery { IsDisabled = false }) ?? new User[0])
                    .Count(u => u != null && u.Policy?.IsAdministrator != true);
            }
            catch (Exception ex) { dto.Error = dto.Error ?? "users: " + ex.Message; }
            return dto;
        }

        // ---------- persistence ----------

        private void Load()
        {
            try
            {
                var path = StorePath;
                if (path == null || !File.Exists(path)) return;
                var s = _json.DeserializeFromFile<StoredSwitchState>(path);
                if (s == null) return;
                _sent = (s.Sent ?? new SwitchSentEntry[0]).Where(x => x != null && x.Key != null).ToList();
                _sentTotal = s.SentTotal;
                _lastSentUtc = s.LastSentUtc;
                _lastSentTo = s.LastSentTo;
                _countDate = s.CountDate;
                _countToday = s.CountToday;
                if (_countDate == null) { _countDate = ServerSwitchLogic.Day(Today); _countToday = ServerSwitchLogic.CountToday(_sent, Today); }
            }
            catch (Exception ex)
            {
                _error = "could not read serverswitch.json: " + ex.Message;
                _logger.Warn("CoveHelper: Server switch: could not read serverswitch.json: {0}", ex.Message);
            }
        }

        private void Save()
        {
            try
            {
                var path = StorePath;
                if (path == null) return;
                StoredSwitchState s;
                lock (_lock) s = new StoredSwitchState { SentTotal = _sentTotal, LastSentUtc = _lastSentUtc, LastSentTo = _lastSentTo, Sent = _sent.ToArray(), CountDate = _countDate, CountToday = _countToday };
                lock (StoreLock)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    var tmp = path + ".tmp";
                    _json.SerializeToFile(s, tmp);
                    if (File.Exists(path)) File.Delete(path);
                    File.Move(tmp, path);
                }
            }
            catch (Exception ex)
            {
                _logger.Warn("CoveHelper: Server switch: could not write serverswitch.json: {0}", ex.Message);
            }
        }

        private static readonly object StoreLock = new object();
    }
}
