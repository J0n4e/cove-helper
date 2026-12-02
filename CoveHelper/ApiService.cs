using System;
using System.Threading.Tasks;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;

namespace CoveHelper
{
    public class PausedDto
    {
        public string User { get; set; }
        public string Device { get; set; }
        public string Client { get; set; }
        public string Item { get; set; }
        public double PausedMinutes { get; set; }
        public long Pings { get; set; }
    }

    public class StatusDto
    {
        public bool Running { get; set; }
        public bool Enabled { get; set; }
        public int MaxPauseMinutes { get; set; }
        public string StartedUtc { get; set; }
        public long SessionsKeptAlive { get; set; }
        public long TotalPings { get; set; }
        public string LastPingUtc { get; set; }
        public long PlayersStopped { get; set; }
        public string LastStopUtc { get; set; }
        public bool StopPlayerAtMax { get; set; }
        public PausedDto[] Paused { get; set; } = new PausedDto[0];
    }

    public class AdminStatusDto
    {
        public string Name { get; set; }
        public string Version { get; set; }
        public StatusDto PauseKeeper { get; set; }
        public ResumeKeeperStatusDto ResumeKeeper { get; set; }
        public SubtitleWatcherStatusDto SubtitleWatcher { get; set; }
        public NewItemsStatusDto NewItems { get; set; }
        public MarkersStatusDto Markers { get; set; }
        public PlaybackInsightStatusDto PlaybackInsight { get; set; }
        public LibraryStatsStatusDto LibraryStats { get; set; }
        public ServerSwitchStatusDto ServerSwitch { get; set; }
        public UpdateStatusDto Update { get; set; }
    }

    /// <summary>Contract used by the Cove app. Keep field names stable.</summary>
    public class PauseKeeperInfoDto
    {
        public bool Enabled { get; set; }
        public bool Running { get; set; }
        public int MaxPauseMinutes { get; set; }
        public bool StopPlayerAtMax { get; set; }
        public long SessionsKeptAlive { get; set; }
        public long PlayersStopped { get; set; }
        public int PausedNow { get; set; }
    }

    public class ResumeKeeperInfoDto
    {
        public bool Enabled { get; set; }
        public int MinResumeSeconds { get; set; }
        public bool KeepResumeForPlayed { get; set; }
        public long ResumePointsKept { get; set; }
    }

    public class SubtitleWatcherInfoDto
    {
        public bool Enabled { get; set; }
        public bool Running { get; set; }
        public int Folders { get; set; }
        public long Scans { get; set; }
    }

    public class NewItemsInfoDto
    {
        public bool Enabled { get; set; }
        public int DelaySeconds { get; set; }
        public long Sent { get; set; }
    }

    public class MarkersInfoDto
    {
        public bool Enabled { get; set; }
        public bool FillCreditsFromSeason { get; set; }
        public int IntrosFilled { get; set; }
        public int CreditsFilled { get; set; }
        public string LastRunUtc { get; set; }
    }

    [Route("/CoveHelper/Markers/Undo", "POST", Summary = "Remove every marker Cove Helper added and turn FillMarkers off")]
    [Authenticated(Roles = "Admin")]
    public class PostCoveHelperMarkersUndo : IReturn<UndoMarkersDto> { }

    [Route("/CoveHelper/Markers/Run", "POST", Summary = "Run 'Cove Helper: fill missing markers' now")]
    [Authenticated(Roles = "Admin")]
    public class PostCoveHelperMarkersRun : IReturn<MarkersStatusDto> { }

    [Route("/CoveHelper/Markers/{ItemId}", "GET", Summary = "Intro/credits markers of one item (seconds) and where they came from")]
    [Authenticated(Roles = "Admin")]
    public class GetCoveHelperMarkers : IReturn<ItemMarkersDto>
    {
        [ApiMember(Name = "ItemId", IsRequired = true, DataType = "string", ParameterType = "path", Verb = "GET")]
        public string ItemId { get; set; }
    }

    [Route("/CoveHelper/Added", "GET", Summary = "Recently added items visible to the calling user, newest first")]
    [Authenticated]
    public class GetCoveHelperAdded : IReturn<AddedResponse>
    {
        [ApiMember(Name = "since", Description = "ISO-8601; only events after this time", IsRequired = false, DataType = "string", ParameterType = "query", Verb = "GET")]
        public string Since { get; set; }
        [ApiMember(Name = "limit", Description = "Max items (default 50, max 200)", IsRequired = false, DataType = "int", ParameterType = "query", Verb = "GET")]
        public int? Limit { get; set; }
    }

    public class InfoDto
    {
        public string Name { get; set; }
        public string Version { get; set; }
        public string PluginId { get; set; }
        public int SettingsSchema { get; set; }
        public string[] Capabilities { get; set; }
        public PauseKeeperInfoDto PauseKeeper { get; set; }
        public ResumeKeeperInfoDto ResumeKeeper { get; set; }
        public SubtitleWatcherInfoDto SubtitleWatcher { get; set; }
        public NewItemsInfoDto NewItems { get; set; }
        public MarkersInfoDto Markers { get; set; }
        public PlaybackInsightInfoDto PlaybackInsight { get; set; }
        public LibraryStatsInfoDto LibraryStats { get; set; }
        public ServerSwitchInfoDto ServerSwitch { get; set; }
    }

    [Route("/CoveHelper/SwitchNotice/Test", "POST", Summary = "Send the server switch start message (saved settings) to the calling admin's sessions")]
    [Authenticated(Roles = "Admin")]
    public class PostCoveHelperSwitchNoticeTest : IReturn<SwitchTestResultDto> { }

    [Route("/CoveHelper/Playback/Insight", "GET", Summary = "Server-side playback facts for one item (load, hardware, limits, subtitle costs) before playback")]
    [Authenticated]
    public class GetCoveHelperPlaybackInsight : IReturn<PlaybackInsightDto>
    {
        [ApiMember(Name = "ItemId", IsRequired = true, DataType = "string", ParameterType = "query", Verb = "GET")]
        public string ItemId { get; set; }
        [ApiMember(Name = "MediaSourceId", IsRequired = false, DataType = "string", ParameterType = "query", Verb = "GET")]
        public string MediaSourceId { get; set; }
        [ApiMember(Name = "SubtitleStreamIndex", Description = "Optional: only judge this subtitle track", IsRequired = false, DataType = "int", ParameterType = "query", Verb = "GET")]
        public int? SubtitleStreamIndex { get; set; }
    }

    [Route("/CoveHelper/Stats/Insights", "GET", Summary = "Cove Activity → Insights, pre-computed (server-wide, admins only)")]
    [Authenticated(Roles = "Admin")]
    public class GetCoveHelperStatsInsights : IReturn<StatsInsightsResponse>
    {
        [ApiMember(Name = "Range", Description = "month | year | all (default: all three)", IsRequired = false, DataType = "string", ParameterType = "query", Verb = "GET")]
        public string Range { get; set; }
    }

    [Route("/CoveHelper/Stats/YearInReview", "GET", Summary = "Cove Activity → Year in review for one user and year, pre-computed")]
    [Authenticated]
    public class GetCoveHelperStatsYear : IReturn<StatsYearResponse>
    {
        [ApiMember(Name = "UserId", Description = "Default: the caller. Other users: admins only", IsRequired = false, DataType = "string", ParameterType = "query", Verb = "GET")]
        public string UserId { get; set; }
        [ApiMember(Name = "Year", Description = "Default: the current year", IsRequired = false, DataType = "int", ParameterType = "query", Verb = "GET")]
        public int? Year { get; set; }
    }

    [Route("/CoveHelper/Stats/Cleanup", "GET", Summary = "Cove Activity → Cleanup list, pre-computed (admins only)")]
    [Authenticated(Roles = "Admin")]
    public class GetCoveHelperStatsCleanup : IReturn<StatsCleanupResponse>
    {
        [ApiMember(Name = "LibraryId", IsRequired = false, DataType = "string", ParameterType = "query", Verb = "GET")]
        public string LibraryId { get; set; }
        [ApiMember(Name = "Type", Description = "Movie | Series", IsRequired = false, DataType = "string", ParameterType = "query", Verb = "GET")]
        public string Type { get; set; }
    }

    [Route("/CoveHelper/Stats/Refresh", "POST", Summary = "Run 'Cove Helper: library statistics' now")]
    [Authenticated(Roles = "Admin")]
    public class PostCoveHelperStatsRefresh : IReturn<LibraryStatsStatusDto> { }

    [Route("/CoveHelper/Info", "GET", Summary = "Cove Helper info for apps")]
    [Authenticated]
    public class GetCoveHelperInfo : IReturn<InfoDto> { }

    [Route("/CoveHelper/Status", "GET", Summary = "Cove Helper live status")]
    [Authenticated(Roles = "Admin")]
    public class GetCoveHelperStatus : IReturn<AdminStatusDto> { }

    [Route("/CoveHelper/Update/Check", "POST", Summary = "Check for a Cove Helper update now")]
    [Authenticated(Roles = "Admin")]
    public class PostCoveHelperUpdateCheck : IReturn<UpdateStatusDto> { }

    public class RestartDto
    {
        public bool Restarting { get; set; }
        public string Reason { get; set; }
    }

    [Route("/CoveHelper/Restart", "POST", Summary = "Restart Emby now")]
    [Authenticated(Roles = "Admin")]
    public class PostCoveHelperRestart : IReturn<RestartDto> { }

    public class CoveHelperService : IService, IRequiresRequest
    {
        public const int SettingsSchemaVersion = 8;
        private readonly IAuthorizationContext _authContext;

        public CoveHelperService(IAuthorizationContext authContext) { _authContext = authContext; }

        public IRequest Request { get; set; }

        public object Post(PostCoveHelperRestart request)
        {
            string user = null;
            try { user = _authContext.GetAuthorizationInfo(Request)?.User?.Name; } catch { }
            var reason = UpdateManager.RequestRestart(user);
            return reason == null ? new RestartDto { Restarting = true } : new RestartDto { Restarting = false, Reason = reason };
        }

        public object Get(GetCoveHelperInfo request)
        {
            var s = PauseKeeperEntryPoint.Snapshot();
            var rk = CoveHelper.ResumeKeeper.Snapshot();
            var sw = CoveHelper.SubtitleWatcher.Snapshot();
            var caps = new System.Collections.Generic.List<string> { "pauseKeeper", "autoUpdate", "manage" };
            if (rk.Enabled) caps.Add("resumeKeeper");
            if (sw.Enabled) caps.Add("subtitleWatcher");
            var ni = NewItemsWatcher.Snapshot();
            if (ni.Enabled) caps.Add("newItems");
            var mk = MarkerFiller.Snapshot();
            if (mk.Enabled) caps.Add("markers");
            var pi = CoveHelper.PlaybackInsight.Info();
            if (pi.Enabled) caps.Add("playbackInsight");
            var ls = CoveHelper.LibraryStats.Info();
            if (ls.Enabled) caps.Add("libraryStats");
            var ss = CoveHelper.ServerSwitch.Info();
            if (ss.Enabled) caps.Add("serverSwitch");
            return new InfoDto
            {
                Name = Plugin.PluginName,
                Version = UpdateManager.InstalledVersionString,
                PluginId = Plugin.PluginGuid,
                SettingsSchema = SettingsSchemaVersion,
                Capabilities = caps.ToArray(),
                PauseKeeper = new PauseKeeperInfoDto
                {
                    Enabled = s.Enabled,
                    Running = s.Running,
                    MaxPauseMinutes = s.MaxPauseMinutes,
                    StopPlayerAtMax = s.StopPlayerAtMax,
                    SessionsKeptAlive = s.SessionsKeptAlive,
                    PlayersStopped = s.PlayersStopped,
                    PausedNow = s.Paused?.Length ?? 0
                },
                ResumeKeeper = new ResumeKeeperInfoDto { Enabled = rk.Enabled, MinResumeSeconds = rk.MinResumeSeconds, KeepResumeForPlayed = rk.KeepResumeForPlayed, ResumePointsKept = rk.ResumePointsKept },
                SubtitleWatcher = new SubtitleWatcherInfoDto { Enabled = sw.Enabled, Running = sw.Running, Folders = sw.Folders, Scans = sw.Scans },
                NewItems = new NewItemsInfoDto { Enabled = ni.Enabled, DelaySeconds = ni.DelaySeconds, Sent = ni.Sent },
                Markers = new MarkersInfoDto { Enabled = mk.Enabled, FillCreditsFromSeason = mk.FillCreditsFromSeason, IntrosFilled = mk.IntrosFilled, CreditsFilled = mk.CreditsFilled, LastRunUtc = mk.LastRunUtc },
                PlaybackInsight = pi,
                LibraryStats = ls,
                ServerSwitch = ss
            };
        }

        public object Get(GetCoveHelperStatus request) => new AdminStatusDto
        {
            Name = Plugin.PluginName,
            Version = UpdateManager.InstalledVersionString,
            PauseKeeper = PauseKeeperEntryPoint.Snapshot(),
            ResumeKeeper = CoveHelper.ResumeKeeper.Snapshot(),
            SubtitleWatcher = CoveHelper.SubtitleWatcher.Snapshot(),
            NewItems = NewItemsWatcher.Snapshot(),
            Markers = MarkerFiller.Snapshot(),
            PlaybackInsight = CoveHelper.PlaybackInsight.Snapshot(),
            LibraryStats = CoveHelper.LibraryStats.Snapshot(),
            ServerSwitch = CoveHelper.ServerSwitch.Snapshot(),
            Update = UpdateManager.Snapshot()
        };

        public object Get(GetCoveHelperAdded request)
        {
            MediaBrowser.Controller.Entities.User user = null;
            try { user = _authContext.GetAuthorizationInfo(Request)?.User; } catch { }
            DateTimeOffset? since = null;
            if (!string.IsNullOrWhiteSpace(request.Since) && DateTimeOffset.TryParse(request.Since, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var s)) since = s;
            return new AddedResponse
            {
                Items = NewItemsWatcher.Added(user, since, request.Limit ?? 50),
                Now = NewItemsWatcher.Iso(DateTimeOffset.UtcNow)
            };
        }

        public object Get(GetCoveHelperPlaybackInsight request)
        {
            MediaBrowser.Controller.Entities.User user = null;
            try { user = _authContext.GetAuthorizationInfo(Request)?.User; } catch { }
            try
            {
                return CoveHelper.PlaybackInsight.Build(user, Request, request.ItemId, request.MediaSourceId, request.SubtitleStreamIndex);
            }
            catch (CoveHelper.PlaybackInsight.InsightException e)
            {
                if (e.Status == 400) throw new ArgumentException(e.Message);
                if (e.Status == 401) throw new System.Security.SecurityException(e.Message);
                throw new MediaBrowser.Common.Extensions.ResourceNotFoundException(e.Message);
            }
        }

        private MediaBrowser.Controller.Entities.User Caller()
        {
            try { return _authContext.GetAuthorizationInfo(Request)?.User; } catch { return null; }
        }

        private static object Stats(Func<object> f)
        {
            try { return f(); }
            catch (StatsException e)
            {
                if (e.Status == 400) throw new ArgumentException(e.Message);
                if (e.Status == 401 || e.Status == 403) throw new System.Security.SecurityException(e.Message);
                throw new MediaBrowser.Common.Extensions.ResourceNotFoundException(e.Message);
            }
        }

        public object Get(GetCoveHelperStatsInsights request) => Stats(() => CoveHelper.LibraryStats.Insights(request.Range));

        public object Get(GetCoveHelperStatsYear request) => Stats(() => CoveHelper.LibraryStats.YearInReview(Caller(), request.UserId, request.Year));

        public object Get(GetCoveHelperStatsCleanup request) => Stats(() => CoveHelper.LibraryStats.Cleanup(Caller(), request.LibraryId, request.Type));

        public object Post(PostCoveHelperStatsRefresh request) => Stats(() =>
        {
            if (!Plugin.Instance.Configuration.LibraryStats) throw new StatsException(404, "Library Stats is off (setting LibraryStats)");
            CoveHelper.LibraryStats.QueueNow();
            return CoveHelper.LibraryStats.Snapshot();
        });

        public async Task<object> Post(PostCoveHelperSwitchNoticeTest request) => await CoveHelper.ServerSwitch.TestAsync(Caller()).ConfigureAwait(false);

        public object Post(PostCoveHelperMarkersUndo request) => MarkerFiller.Undo();

        public object Post(PostCoveHelperMarkersRun request)
        {
            MarkerFiller.QueueNow();
            return MarkerFiller.Snapshot();
        }

        public object Get(GetCoveHelperMarkers request) => MarkerFiller.ForItem(request.ItemId);

        public async Task<object> Post(PostCoveHelperUpdateCheck request) => await UpdateManager.CheckNowAsync().ConfigureAwait(false);
    }
}
