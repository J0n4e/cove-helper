using System;
using System.Collections.Generic;
using CoveHelper;
using L = CoveHelper.ServerSwitchLogic;

static class P
{
    static int fail;
    static void Eq(object a, object b, string what) { if (!Equals(a, b)) { fail++; Console.WriteLine($"FAIL {what}: {a} != {b}"); } else Console.WriteLine($"ok   {what}"); }
    static DateTime D(string s) { L.TryParseDeadline(s, out var d); return d; }

    static int Main()
    {
        var dl = D("2027-01-15");
        Eq(L.FormatDate(dl), "15 January 2027", "date format");
        Eq(L.Render("{daysText} left, {days}, {date}", dl, D("2026-12-23")), "23 days left, 23, 15 January 2027", "N days");
        Eq(L.Render("Only {daysText} left", dl, D("2027-01-14")), "Only 1 day left", "1 day");
        Eq(L.Render("Only {daysText} left ({days})", dl, D("2027-01-15")), "Only 0 days left (0)", "0 days on deadline day");
        Eq(L.DaysLeft(D("2027-02-01"), dl), 0, "days never negative");
        Eq(L.Render(null, dl, dl), "", "null template");

        Eq(L.InactiveReason(false, "2027-01-15", D("2026-12-01")), "off", "disabled");
        Eq(L.InactiveReason(true, "", D("2026-12-01")), "Set a deadline", "empty deadline");
        Eq(L.InactiveReason(true, "15.01.2027", D("2026-12-01")), "Set a deadline", "bad deadline format");
        Eq(L.InactiveReason(true, "2027-01-15", D("2027-01-15")), null, "active on deadline day");
        Eq(L.InactiveReason(true, "2027-01-15", D("2027-01-16")), "deadline passed", "stops after deadline");

        Eq(L.RecipientReason(true, false, true), "admin", "admin skipped");
        Eq(L.RecipientReason(false, true, true), "excluded user", "excluded skipped");
        Eq(L.RecipientReason(false, false, false), "client does not support DisplayMessage", "no DisplayMessage");
        Eq(L.RecipientReason(false, false, true), null, "normal user ok");
        Eq(L.IsExcluded(new[] { "AB12-cd" }, "ab12CD"), true, "exclusion id normalised");
        Eq(L.IsExcluded(new[] { "x" }, "y", null), false, "not excluded");
        Eq(L.IsExcluded(null, "y"), false, "null exclusions");

        Eq(L.IsShortPlay(TimeSpan.FromSeconds(59)), true, "59 s short");
        Eq(L.IsShortPlay(TimeSpan.FromSeconds(60)), false, "60 s not short");
        Eq(L.IsShortPlay(null), false, "unknown duration not short");

        var log = new List<SwitchSentEntry>();
        var d1 = D("2026-12-01"); var d2 = D("2026-12-02");
        Eq(L.SentToday(log, "u1", L.Start, d1), false, "fresh: not sent");
        L.MarkSent(log, "u1", L.Start, d1);
        Eq(L.SentToday(log, "u1", L.Start, d1), true, "sent today");
        Eq(L.SentToday(log, "u1", L.End, d1), false, "other type independent");
        Eq(L.SentToday(log, "u2", L.Start, d1), false, "other user independent");
        Eq(L.SentToday(log, "u1", L.Start, d2), false, "next day sends again");
        L.MarkSent(log, "u2", L.End, d1);
        Eq(L.CountToday(log, d1), 2, "count today");
        L.MarkSent(log, "u1", L.Start, d2);
        Eq(L.SentToday(log, "u1", L.Start, d2), true, "sent day 2");
        Eq(L.CountToday(log, d2), 1, "count day 2");
        L.MarkSent(log, "u3", L.Start, D("2026-12-05"));
        Eq(log.Count, 1, "old records pruned");

        // ---- frequency ----
        var t0 = new DateTime(2026, 12, 2, 20, 0, 0, DateTimeKind.Utc);
        var recent = new Dictionary<string, DateTime>();
        var flog = new List<SwitchSentEntry>();
        string F(string freq, string type, string sess, string item, DateTime now)
        {
            var r = L.FrequencyReason(freq, flog, "u1", type, now.Date, recent, sess, item, now);
            if (r == null) L.MarkSent(flog, "u1", type, now.Date);
            return r;
        }
        Eq(F("EveryPlay", L.Start, "s1", "i1", t0), null, "every play: first start");
        Eq(F("EveryPlay", L.End, "s1", "i1", t0.AddMinutes(1)), null, "every play: end");
        Eq(F("EveryPlay", L.End, "s1", "i1", t0.AddMinutes(1.5)), null, "every play: end again (no dedupe on end)");
        Eq(F("EveryPlay", L.Start, "s1", "i1", t0.AddSeconds(90)), "same item restarted within 2 min", "every play: restart within 2 min deduped");
        Eq(F("EveryPlay", L.Start, "s1", "i2", t0.AddSeconds(91)), null, "every play: other item sends");
        Eq(F("EveryPlay", L.Start, "s2", "i1", t0.AddSeconds(92)), null, "every play: other session sends");
        Eq(F("EveryPlay", L.Start, "s1", "i1", t0.AddMinutes(2)), null, "every play: same item after 2 min sends");
        Eq(F("EveryPlay", L.Start, "s1", "i1", t0.AddMinutes(30)), null, "every play: same item later sends (2nd day-play)");
        Eq(F("everyplay", L.Start, "s1", "i1", t0.AddMinutes(31)), "same item restarted within 2 min", "frequency case-insensitive");
        Eq(F(null, L.Start, "s9", "i9", t0), null, "null frequency = every play");
        flog.Clear();
        Eq(F("OncePerDay", L.Start, "s1", "i5", t0), null, "once a day: first");
        Eq(F("OncePerDay", L.Start, "s1", "i6", t0.AddHours(1)), "already sent today", "once a day: second blocked");
        Eq(F("OncePerDay", L.End, "s1", "i6", t0.AddHours(1)), null, "once a day: end independent");
        Eq(F("OncePerDay", L.Start, "s1", "i6", t0.AddDays(1)), null, "once a day: next day");
        Eq(L.NormalizeFrequency("bogus"), "EveryPlay", "unknown frequency -> EveryPlay");
        Eq(L.NormalizeFrequency(" oncePerDay "), "OncePerDay", "OncePerDay parsed");

        // ---- display ----
        Eq(L.TimeoutMs("UntilClosed", 15), (long?)null, "until closed: no TimeoutMs");
        Eq(L.TimeoutMs(null, 15), (long?)null, "default display: no TimeoutMs");
        Eq(L.TimeoutMs("Timed", 60), (long?)60000, "timed 60 s");
        Eq(L.TimeoutMs("Timed", 1), (long?)5000, "timed clamped low");
        Eq(L.TimeoutMs("Timed", 999), (long?)120000, "timed clamped high");

        // ---- config defaults / migration (Emby stores the config with XmlSerializer) ----
        var fresh = new CoveHelper.Configuration.PluginConfiguration();
        Eq(fresh.SwitchFrequency, "EveryPlay", "new install: every play");
        Eq(fresh.SwitchDisplay, "UntilClosed", "new install: until closed");
        var beta12 = @"<?xml version=""1.0""?><PluginConfiguration xmlns:xsi=""http://www.w3.org/2001/XMLSchema-instance"" xmlns:xsd=""http://www.w3.org/2001/XMLSchema"">
<SwitchNoticeEnabled>true</SwitchNoticeEnabled><SwitchDeadline>2027-01-15</SwitchDeadline><SwitchOnStart>true</SwitchOnStart><SwitchOnEnd>true</SwitchOnEnd>
<SwitchTimeoutSeconds>60</SwitchTimeoutSeconds><Enabled>true</Enabled><MaxPauseMinutes>120</MaxPauseMinutes></PluginConfiguration>";
        var xs = new System.Xml.Serialization.XmlSerializer(typeof(CoveHelper.Configuration.PluginConfiguration));
        var old = (CoveHelper.Configuration.PluginConfiguration)xs.Deserialize(new System.IO.StringReader(beta12));
        Eq(old.SwitchFrequency, "EveryPlay", "beta.12 config migrates to every play");
        Eq(old.SwitchDisplay, "UntilClosed", "beta.12 config migrates to until closed");
        Eq(old.SwitchTimeoutSeconds, 60, "beta.12 timeout kept");
        Eq(old.SwitchDeadline, "2027-01-15", "beta.12 deadline kept");
        var sw = new System.IO.StringWriter(); old.SwitchFrequency = "OncePerDay"; xs.Serialize(sw, old);
        var back = (CoveHelper.Configuration.PluginConfiguration)xs.Deserialize(new System.IO.StringReader(sw.ToString()));
        Eq(back.SwitchFrequency, "OncePerDay", "explicit once a day survives save/load");

        // beta.14: {newServer}
        Eq(L.Render("ready on {newServer}", dl, dl, "Jellyfin"), "ready on Jellyfin", "newServer with value");
        Eq(L.Render("ready on {newServer}", dl, dl, "  Plex  "), "ready on Plex", "newServer trimmed");
        Eq(L.Render("ready on {newServer}", dl, dl, ""), "ready on the new server", "newServer empty");
        Eq(L.Render("ready on {newServer}", dl, dl, "   "), "ready on the new server", "newServer whitespace");
        Eq(L.Render("ready on {newServer}", dl, dl), "ready on the new server", "newServer null");
        Eq(L.Render(fresh.SwitchEndText, dl, D("2027-01-14"), "Jellyfin"), "Only 1 day left until this server is switched off (15 January 2027). Message the admin to get your Jellyfin account.", "new default end text");
        Eq(fresh.SwitchNewServer, "", "new install: new server empty");
        Eq(fresh.SwitchStartText.Contains("Jellyfin") || fresh.SwitchStartText.Contains("Emby") || fresh.SwitchEndText.Contains("Jellyfin") || fresh.SwitchEndText.Contains("Emby"), false, "defaults neutral");
        var oldStart = "This Emby server will be switched off on {date}. Your new account is ready on Jellyfin, with your history included. Please message the Admin to switch. 🙂";
        var oldEnd = "Only {daysText} left until Emby is switched off ({date}). Message the Admin to get your Jellyfin account.";
        var beta13 = @"<?xml version=""1.0""?><PluginConfiguration xmlns:xsi=""http://www.w3.org/2001/XMLSchema-instance"" xmlns:xsd=""http://www.w3.org/2001/XMLSchema"">
<SwitchNoticeEnabled>true</SwitchNoticeEnabled><SwitchDeadline>2027-01-15</SwitchDeadline><SwitchStartHeader>Important: server change</SwitchStartHeader>
<SwitchStartText>" + oldStart + @"</SwitchStartText><SwitchEndHeader>Reminder</SwitchEndHeader><SwitchEndText>" + oldEnd + @"</SwitchEndText>
<SwitchFrequency>EveryPlay</SwitchFrequency><SwitchDisplay>UntilClosed</SwitchDisplay></PluginConfiguration>";
        var b13 = (CoveHelper.Configuration.PluginConfiguration)xs.Deserialize(new System.IO.StringReader(beta13));
        Eq(b13.SwitchStartText, oldStart, "beta.13 start text preserved (xml)");
        Eq(b13.SwitchEndText, oldEnd, "beta.13 end text preserved (xml)");
        Eq(b13.SwitchStartHeader, "Important: server change", "beta.13 start header preserved");
        Eq(b13.SwitchNewServer, "", "beta.13 xml: new server loads empty");
        var j13 = "{\"SwitchNoticeEnabled\":true,\"SwitchDeadline\":\"2027-01-15\",\"SwitchStartText\":\"" + oldStart + "\",\"SwitchEndText\":\"" + oldEnd + "\"}";
        var bj = System.Text.Json.JsonSerializer.Deserialize<CoveHelper.Configuration.PluginConfiguration>(j13);
        Eq(bj.SwitchStartText, oldStart, "beta.13 start text preserved (json)");
        Eq(bj.SwitchEndText, oldEnd, "beta.13 end text preserved (json)");
        Eq(bj.SwitchNewServer, "", "beta.13 json: new server loads empty");

        Console.WriteLine(fail == 0 ? "ALL PASS" : fail + " FAILED");
        return fail == 0 ? 0 : 1;
    }
}
