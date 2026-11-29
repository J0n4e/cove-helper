using System;
using System.Collections.Generic;
using CoveHelper;

static class P
{
    static int fail;
    static void Eq(object a, object b, string what) { if (!Equals(a, b)) { fail++; Console.WriteLine($"FAIL {what}: {a} != {b}"); } else Console.WriteLine($"ok   {what}"); }
    const long S = 10_000_000L;

    static int Main()
    {
        Eq(MarkerLogic.IsCreditsName("End Credits"), true, "end credits");
        Eq(MarkerLogic.IsCreditsName("Générique de fin"), true, "générique de fin");
        Eq(MarkerLogic.IsCreditsName("Abspann"), true, "abspann");
        Eq(MarkerLogic.IsCreditsName("Титры"), true, "титры");
        Eq(MarkerLogic.IsCreditsName("Napisy końcowe"), true, "napisy końcowe");
        Eq(MarkerLogic.IsCreditsName("Opening Credits"), false, "opening credits not credits");
        Eq(MarkerLogic.IsCreditsName("Chapter 12"), false, "chapter 12");
        Eq(MarkerLogic.IsCreditsName("Edward"), false, "edward not ed");
        Eq(MarkerLogic.IsIntroName("Opening Credits"), true, "opening credits intro");
        Eq(MarkerLogic.IsIntroName("Vorspann"), true, "vorspann");
        Eq(MarkerLogic.IsIntroName("Introduction"), true, "introduction");
        Eq(MarkerLogic.IsIntroName("Operation"), false, "operation not op");

        var run = 2700 * S;
        var ch = new List<ChapterLite> {
            new ChapterLite("Recap", 0, 0), new ChapterLite("Intro", 60 * S, 0), new ChapterLite("Part 1", 150 * S, 0),
            new ChapterLite("Ending", 1200 * S, 0), new ChapterLite("Credits", 2600 * S, 0) };
        var g = MarkerLogic.FromChapterNames(ch, run);
        Eq(g.IntroStart, (long?)(60 * S), "intro start"); Eq(g.IntroEnd, (long?)(150 * S), "intro end");
        Eq(g.CreditsStart, (long?)(2600 * S), "credits = last match, not mid-episode 'Ending'");

        ch.Add(new ChapterLite("Credits", 2610 * S, 3)); ch.Add(new ChapterLite("x", 60 * S, 1));
        g = MarkerLogic.FromChapterNames(ch, run);
        Eq(g.IntroStart, (long?)null, "existing intro kept"); Eq(g.CreditsStart, (long?)null, "existing credits kept");

        var early = new List<ChapterLite> { new ChapterLite("Chapter 1", 0, 0), new ChapterLite("Credits", 100 * S, 0), new ChapterLite("Chapter 3", 300 * S, 0) };
        Eq(MarkerLogic.FromChapterNames(early, run).CreditsStart, (long?)null, "credits in first half ignored");

        var sib = new List<KeyValuePair<long, long>> {
            new KeyValuePair<long,long>(2700*S, 2610*S), new KeyValuePair<long,long>(2650*S, 2560*S), new KeyValuePair<long,long>(2720*S, 2630*S) };
        Eq(MarkerLogic.FromSeason(sib, 2690 * S), (long?)(2600 * S), "season median lead 90 s");
        Eq(MarkerLogic.FromSeason(sib, 3600 * S), (long?)null, "runtime off by >10 %");
        Eq(MarkerLogic.FromSeason(sib.GetRange(0, 2), 2690 * S), (long?)null, "needs ≥3 siblings");
        Console.WriteLine(fail == 0 ? "ALL OK" : $"{fail} FAILED");
        return fail == 0 ? 0 : 1;
    }
}
