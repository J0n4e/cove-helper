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

        Console.WriteLine(fail == 0 ? "ALL PASS" : fail + " FAILED");
        return fail == 0 ? 0 : 1;
    }
}
