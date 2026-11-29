using MediaBrowser.Model.Plugins;

namespace PauseKeeper.Configuration
{
    public class PluginConfiguration : BasePluginConfiguration
    {
        public bool Enabled { get; set; } = true;
        public int MaxPauseMinutes { get; set; } = 120;
        public bool VerboseLogging { get; set; } = false;
        /// <summary>When MaxPauseMinutes is reached: false = let Emby end the session (v0.1); true = stop the player.</summary>
        public bool StopPlayerAtMax { get; set; } = true;
        /// <summary>Show a short message on the player before stopping it.</summary>
        public bool ShowStopMessage { get; set; } = true;
        public string StopMessage { get; set; } = "Playback stopped after a long pause.";
    }
}
