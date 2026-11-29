using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;

namespace PauseKeeper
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

    [Route("/PauseKeeper/Status", "GET", Summary = "Pause Keeper live status")]
    [Authenticated(Roles = "Admin")]
    public class GetPauseKeeperStatus : IReturn<StatusDto> { }

    public class PauseKeeperStatusService : IService
    {
        public object Get(GetPauseKeeperStatus request) => PauseKeeperEntryPoint.Snapshot();
    }
}
