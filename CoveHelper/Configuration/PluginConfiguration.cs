using MediaBrowser.Model.Plugins;

namespace CoveHelper.Configuration
{
    public class PluginConfiguration : BasePluginConfiguration
    {
        // ---- Pause Keeper (same keys as the old Pause Keeper plugin) ----
        public bool Enabled { get; set; } = true;
        public int MaxPauseMinutes { get; set; } = 120;
        public bool VerboseLogging { get; set; } = false;
        /// <summary>When MaxPauseMinutes is reached: false = let Emby end the session; true = stop the player.</summary>
        public bool StopPlayerAtMax { get; set; } = true;
        /// <summary>Show a short message on the player before stopping it.</summary>
        public bool ShowStopMessage { get; set; } = true;
        public string StopMessage { get; set; } = "Playback stopped after a long pause.";

        // ---- Updates ----
        /// <summary>Check GitHub releases and install signed updates automatically.</summary>
        public bool AutoUpdate { get; set; } = true;
        /// <summary>After an update, restart Emby automatically once nobody is playing anything.</summary>
        public bool AutoRestart { get; set; } = true;
        /// <summary>Also install pre-releases (X.Y.Z-beta.N).</summary>
        public bool BetaUpdates { get; set; } = false;
    }
}
