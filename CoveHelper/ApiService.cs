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

    public class InfoDto
    {
        public string Name { get; set; }
        public string Version { get; set; }
        public string[] Capabilities { get; set; }
        public PauseKeeperInfoDto PauseKeeper { get; set; }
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

    public class CoveHelperService : IService
    {
        public object Get(GetCoveHelperInfo request)
        {
            var s = PauseKeeperEntryPoint.Snapshot();
            return new InfoDto
            {
                Name = Plugin.PluginName,
                Version = UpdateManager.VersionString(UpdateManager.InstalledVersion),
                Capabilities = new[] { "pauseKeeper", "autoUpdate" },
                PauseKeeper = new PauseKeeperInfoDto
                {
                    Enabled = s.Enabled,
                    Running = s.Running,
                    MaxPauseMinutes = s.MaxPauseMinutes,
                    StopPlayerAtMax = s.StopPlayerAtMax,
                    SessionsKeptAlive = s.SessionsKeptAlive,
                    PlayersStopped = s.PlayersStopped,
                    PausedNow = s.Paused?.Length ?? 0
                }
            };
        }

        public object Get(GetCoveHelperStatus request) => new AdminStatusDto
        {
            Name = Plugin.PluginName,
            Version = UpdateManager.VersionString(UpdateManager.InstalledVersion),
            PauseKeeper = PauseKeeperEntryPoint.Snapshot(),
            Update = UpdateManager.Snapshot()
        };

        public async Task<object> Post(PostCoveHelperUpdateCheck request) => await UpdateManager.CheckNowAsync().ConfigureAwait(false);
    }
}
