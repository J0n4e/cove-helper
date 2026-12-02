using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace CoveHelper
{
    /// <summary>One "already sent" record: user + message type ("start"/"end") → server-local date (yyyy-MM-dd).</summary>
    public class SwitchSentEntry
    {
        public string Key { get; set; }
        public string Date { get; set; }
    }

    /// <summary>Pure rules of the Server switch notice (no Emby types, tested in tests/SwitchTest).</summary>
    public static class ServerSwitchLogic
    {
        public const string Start = "start";
        public const string End = "end";
        public static readonly TimeSpan ShortPlay = TimeSpan.FromSeconds(60);

        public static bool TryParseDeadline(string s, out DateTime date)
        {
            return DateTime.TryParseExact((s ?? "").Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
        }

        /// <summary>"15 January 2027" (English, independent of the server culture).</summary>
        public static string FormatDate(DateTime d) => d.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);

        /// <summary>Whole days from today until the deadline, never below 0.</summary>
        public static int DaysLeft(DateTime today, DateTime deadline) => Math.Max(0, (int)(deadline.Date - today.Date).TotalDays);

        public static string DaysText(int days) => days == 1 ? "1 day" : days.ToString(CultureInfo.InvariantCulture) + " days";

        public const string DefaultNewServer = "the new server";

        /// <summary>Trimmed SwitchNewServer, or "the new server" when empty.</summary>
        public static string NewServerText(string newServer) => string.IsNullOrWhiteSpace(newServer) ? DefaultNewServer : newServer.Trim();

        /// <summary>Replaces {date}, {days}, {daysText} and {newServer}.</summary>
        public static string Render(string template, DateTime deadline, DateTime today, string newServer = null)
        {
            var days = DaysLeft(today, deadline);
            return (template ?? "")
                .Replace("{newServer}", NewServerText(newServer))
                .Replace("{daysText}", DaysText(days))
                .Replace("{days}", days.ToString(CultureInfo.InvariantCulture))
                .Replace("{date}", FormatDate(deadline));
        }

        /// <summary>null = notices are active today; else why not ("off", "Set a deadline", "deadline passed").</summary>
        public static string InactiveReason(bool enabled, string deadline, DateTime today)
        {
            if (!enabled) return "off";
            if (!TryParseDeadline(deadline, out var d)) return "Set a deadline";
            if (today.Date > d.Date) return "deadline passed";
            return null;
        }

        public static string NormalizeId(string id) => (id ?? "").Replace("-", "").Trim().ToLowerInvariant();

        public static bool IsExcluded(IEnumerable<string> excluded, params string[] userIds)
        {
            if (excluded == null) return false;
            var set = new HashSet<string>(excluded.Select(NormalizeId).Where(x => x.Length > 0));
            return userIds.Any(u => !string.IsNullOrEmpty(u) && set.Contains(NormalizeId(u)));
        }

        /// <summary>Recipient check; null = send, else the skip reason.</summary>
        public static string RecipientReason(bool isAdmin, bool excluded, bool supportsDisplayMessage)
        {
            if (isAdmin) return "admin";
            if (excluded) return "excluded user";
            if (!supportsDisplayMessage) return "client does not support DisplayMessage";
            return null;
        }

        /// <summary>A play shorter than 60 s (by wall clock since its start) gets no end message. Unknown duration counts as long.</summary>
        public static bool IsShortPlay(TimeSpan? played) => played.HasValue && played.Value < ShortPlay;

        public static string Key(string userId, string type) => NormalizeId(userId) + "|" + type;
        public static string Day(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        public static bool SentToday(IList<SwitchSentEntry> log, string userId, string type, DateTime today)
        {
            var k = Key(userId, type);
            var day = Day(today);
            return log != null && log.Any(e => e != null && e.Key == k && e.Date == day);
        }

        /// <summary>Records a send and drops records older than yesterday (only "today" matters).</summary>
        public static void MarkSent(List<SwitchSentEntry> log, string userId, string type, DateTime today)
        {
            var k = Key(userId, type);
            var keep = Day(today.AddDays(-1));
            log.RemoveAll(e => e == null || e.Key == k || string.CompareOrdinal(e.Date ?? "", keep) < 0);
            log.Add(new SwitchSentEntry { Key = k, Date = Day(today) });
        }

        // ---- frequency / display ----
        public const string EveryPlay = "EveryPlay";
        public const string OncePerDay = "OncePerDay";
        public const string UntilClosed = "UntilClosed";
        public const string Timed = "Timed";
        public static readonly TimeSpan RepeatGuard = TimeSpan.FromMinutes(2);

        /// <summary>Unknown/empty values fall back to the default "EveryPlay".</summary>
        public static string NormalizeFrequency(string v) => string.Equals((v ?? "").Trim(), OncePerDay, StringComparison.OrdinalIgnoreCase) ? OncePerDay : EveryPlay;

        /// <summary>Unknown/empty values fall back to the default "UntilClosed".</summary>
        public static string NormalizeDisplay(string v) => string.Equals((v ?? "").Trim(), Timed, StringComparison.OrdinalIgnoreCase) ? Timed : UntilClosed;

        /// <summary>TimeoutMs to send: null = Emby web shows an alert box with an OK button that stays until closed.</summary>
        public static long? TimeoutMs(string display, int seconds) =>
            NormalizeDisplay(display) == Timed ? Math.Max(5, Math.Min(120, seconds)) * 1000L : (long?)null;

        /// <summary>
        /// Every-play anti-spam: false if the same start message (session + item) was sent less than 2 min ago
        /// (resume/restart storms); otherwise records it and returns true. Prunes entries older than the guard.
        /// </summary>
        public static bool TryStartGuard(IDictionary<string, DateTime> recent, string sessionId, string itemId, DateTime nowUtc)
        {
            var key = (sessionId ?? "") + "|" + (itemId ?? "");
            foreach (var k in recent.Where(x => nowUtc - x.Value >= RepeatGuard).Select(x => x.Key).ToList()) recent.Remove(k);
            if (recent.TryGetValue(key, out var last) && nowUtc - last < RepeatGuard) return false;
            recent[key] = nowUtc;
            return true;
        }

        /// <summary>null = send; else the skip reason, depending on frequency.</summary>
        public static string FrequencyReason(string frequency, IList<SwitchSentEntry> log, string userId, string type, DateTime today,
            IDictionary<string, DateTime> recentStarts, string sessionId, string itemId, DateTime nowUtc)
        {
            if (NormalizeFrequency(frequency) == OncePerDay)
                return SentToday(log, userId, type, today) ? "already sent today" : null;
            if (type == Start && !TryStartGuard(recentStarts, sessionId, itemId, nowUtc)) return "same item restarted within 2 min";
            return null;
        }

        public static int CountToday(IList<SwitchSentEntry> log, DateTime today)
        {
            var day = Day(today);
            return log == null ? 0 : log.Count(e => e != null && e.Date == day);
        }
    }
}
