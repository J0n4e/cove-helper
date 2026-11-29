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
        public long ResumePointsKept { get; set; }
    }

    public class SubtitleWatcherInfoDto
    {
        public bool Enabled { get; set; }
        public bool Running { get; set; }
        public int Folders { get; set; }
        public long Scans { get; set; }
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
    }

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
        public const int SettingsSchemaVersion = 1;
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
                ResumeKeeper = new ResumeKeeperInfoDto { Enabled = rk.Enabled, MinResumeSeconds = rk.MinResumeSeconds, ResumePointsKept = rk.ResumePointsKept },
                SubtitleWatcher = new SubtitleWatcherInfoDto { Enabled = sw.Enabled, Running = sw.Running, Folders = sw.Folders, Scans = sw.Scans }
            };
        }

        public object Get(GetCoveHelperStatus request) => new AdminStatusDto
        {
            Name = Plugin.PluginName,
            Version = UpdateManager.InstalledVersionString,
            PauseKeeper = PauseKeeperEntryPoint.Snapshot(),
            ResumeKeeper = CoveHelper.ResumeKeeper.Snapshot(),
            SubtitleWatcher = CoveHelper.SubtitleWatcher.Snapshot(),
            Update = UpdateManager.Snapshot()
        };

        public async Task<object> Post(PostCoveHelperUpdateCheck request) => await UpdateManager.CheckNowAsync().ConfigureAwait(false);
    }
}
