using MediaBrowser.Model.Plugins;

namespace CoveHelper.Configuration
{
    public class PluginConfiguration : BasePluginConfiguration
    {
        // ---- Server switch notice (off by default) ----
        /// <summary>Show an on-screen message announcing the Emby switch-off date at playback start/end.</summary>
        public bool SwitchNoticeEnabled { get; set; } = false;
        /// <summary>Switch-off date, yyyy-MM-dd (server-local). Empty = nothing is sent. No messages after this day.</summary>
        public string SwitchDeadline { get; set; } = "";
        /// <summary>Name or address of the new server, used as {newServer} (empty = "the new server"). SettingsSchema 9.</summary>
        public string SwitchNewServer { get; set; } = "";
        public string SwitchStartHeader { get; set; } = "Important: server change";
        public string SwitchStartText { get; set; } = "This server will be switched off on {date}. Your new account is ready on {newServer}. Please message the admin to switch.";
        public string SwitchEndHeader { get; set; } = "Reminder";
        public string SwitchEndText { get; set; } = "Only {daysText} left until this server is switched off ({date}). Message the admin to get your {newServer} account.";
        public bool SwitchOnStart { get; set; } = true;
        public bool SwitchOnEnd { get; set; } = true;
        /// <summary>"EveryPlay" (default; start message deduped per session+item for 2 min) or "OncePerDay" (per user and message type).
        /// Configs from 0.3.0-beta.12 have no value and therefore become "EveryPlay".</summary>
        public string SwitchFrequency { get; set; } = "EveryPlay";
        /// <summary>"UntilClosed" (default; no TimeoutMs → Emby web shows a box with an OK button) or "Timed" (TimeoutMs = SwitchTimeoutSeconds;
        /// Emby web 4.10 ignores the value and shows a toast for ~3 s).</summary>
        public string SwitchDisplay { get; set; } = "UntilClosed";
        /// <summary>Only for SwitchDisplay = "Timed": requested display time (5–120 s).</summary>
        public int SwitchTimeoutSeconds { get; set; } = 15;
        /// <summary>User ids that never get the message (admins never get it anyway).</summary>
        public string[] SwitchExcludedUserIds { get; set; } = new string[0];

        // ---- Pause Keeper (same keys as the old Pause Keeper plugin) ----
        public bool Enabled { get; set; } = true;
        public int MaxPauseMinutes { get; set; } = 120;
        public bool VerboseLogging { get; set; } = false;
        /// <summary>When MaxPauseMinutes is reached: false = let Emby end the session; true = stop the player.</summary>
        public bool StopPlayerAtMax { get; set; } = true;
        /// <summary>Show a short message on the player before stopping it.</summary>
        public bool ShowStopMessage { get; set; } = true;
        public string StopMessage { get; set; } = "Playback stopped after a long pause.";

        // ---- Resume Keeper ----
        /// <summary>Keep resume points below the library's "min resume percentage".</summary>
        public bool KeepShortResume { get; set; } = true;
        /// <summary>Only keep positions of at least this many seconds.</summary>
        public int MinResumeSeconds { get; set; } = 60;

        /// <summary>Also keep resume points for titles already marked played (rewatching); Played stays untouched.</summary>
        public bool KeepResumeForPlayed { get; set; } = true;

        // ---- Subtitle Watcher ----
        /// <summary>Scan an item when a subtitle file appears next to its video.</summary>
        public bool WatchSubtitles { get; set; } = true;

        // ---- New Items ----
        /// <summary>Push "item added" events (movies, episodes, new series) to apps over Emby's WebSocket.</summary>
        public bool NotifyNewItems { get; set; } = true;
        /// <summary>Settle time: send this many seconds after the last change of a new item (metadata, ffprobe).</summary>
        public int NotifyDelaySeconds { get; set; } = 60;

        // ---- Marker Filler ----
        /// <summary>Add missing intro/credits markers (chapter names, season median) to Emby's chapter store.</summary>
        public bool FillMarkers { get; set; } = true;
        /// <summary>Episodes without credits: use the median credits lead of ≥ 3 season siblings of similar runtime.</summary>
        public bool FillCreditsFromSeason { get; set; } = true;

        // ---- Playback Insight ----
        /// <summary>Answer GET /CoveHelper/Playback/Insight (server load, hardware codecs, limits, subtitle costs).</summary>
        public bool PlaybackInsight { get; set; } = true;

        // ---- Library Stats ----
        /// <summary>Pre-compute Cove's Insights, Year in review and Cleanup in a nightly task and serve them under /CoveHelper/Stats.</summary>
        public bool LibraryStats { get; set; } = true;

        // ---- Updates ----
        /// <summary>Check GitHub releases and install signed updates automatically.</summary>
        public bool AutoUpdate { get; set; } = true;
        /// <summary>After an update, restart Emby automatically once nobody is playing anything.</summary>
        public bool AutoRestart { get; set; } = true;
        /// <summary>Also install pre-releases (X.Y.Z-beta.N).</summary>
        public bool BetaUpdates { get; set; } = false;
    }
}
