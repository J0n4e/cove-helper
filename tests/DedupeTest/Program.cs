using System;
using System.Collections.Generic;
using CoveHelper;

static class P
{
    static int fails;
    static void Check(string what, bool ok) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) fails++; }
    static Dictionary<string, string> Ids(params string[] kv) { var d = new Dictionary<string, string>(); for (int i = 0; i < kv.Length; i += 2) d[kv[i]] = kv[i + 1]; return d; }
    static string[] K(MediaIdentity m) => NewItemsDedupe.Keys(m);

    static int Main()
    {
        var t0 = DateTimeOffset.UtcNow;
        var m4k = new MediaIdentity { Type = "Movie", Name = "Dune", Year = 2021, ProviderIds = Ids("Imdb", "tt1160419", "Tmdb", "438631") };
        var mHd = new MediaIdentity { Type = "Movie", Name = "Dune (2021)", Year = 2021, ProviderIds = Ids("tmdb", "438631") };
        var mOther = new MediaIdentity { Type = "Movie", Name = "Dune", Year = 1984, ProviderIds = Ids("Imdb", "tt0087182") };
        var mNoIds = new MediaIdentity { Type = "Movie", Name = "dune ", Year = 2021 };
        Check("movie copies share Tmdb id", NewItemsDedupe.Same(K(m4k), K(mHd)));
        Check("different movie, same name, other year", !NewItemsDedupe.Same(K(m4k), K(mOther)));
        Check("no ids -> Name+Year fallback", NewItemsDedupe.Same(K(m4k), K(mNoIds)));

        var e1 = new MediaIdentity { Type = "Episode", Name = "Pilot", SeriesName = "Lost", SeriesProviderIds = Ids("Tvdb", "73739"), SeasonNumber = 1, EpisodeNumber = 1 };
        var e1b = new MediaIdentity { Type = "Episode", Name = "Pilot (1)", SeriesName = "LOST (2004)", SeriesProviderIds = Ids("Tvdb", "73739"), SeasonNumber = 1, EpisodeNumber = 1 };
        var e2 = new MediaIdentity { Type = "Episode", Name = "Pilot (2)", SeriesName = "Lost", SeriesProviderIds = Ids("Tvdb", "73739"), SeasonNumber = 1, EpisodeNumber = 2 };
        var eOtherShow = new MediaIdentity { Type = "Episode", Name = "Pilot", SeriesName = "Lost Girl", SeriesProviderIds = Ids("Tvdb", "182181"), SeasonNumber = 1, EpisodeNumber = 1 };
        Check("same episode in two libraries (series tvdb + SxE)", NewItemsDedupe.Same(K(e1), K(e1b)));
        Check("next episode is different", !NewItemsDedupe.Same(K(e1), K(e2)));
        Check("other show S1E1 is different", !NewItemsDedupe.Same(K(e1), K(eOtherShow)));

        var s1 = new MediaIdentity { Type = "Series", Name = "Lost", Year = 2004, ProviderIds = Ids("Tvdb", "73739") };
        Check("series vs its episode never merge", !NewItemsDedupe.Same(K(s1), K(e1)));
        var movieLost = new MediaIdentity { Type = "Movie", Name = "Lost", Year = 2004 };
        Check("movie and series with the same name never merge", !NewItemsDedupe.Same(K(s1), K(movieLost)));

        var cands = new List<(string[] Keys, DateTimeOffset When)> { (K(mOther), t0), (K(m4k), t0.AddHours(-7)), (K(m4k), t0.AddHours(-5)) };
        Check("FindMatch skips > 6 h, finds the 5 h-old copy", NewItemsDedupe.FindMatch(K(mHd), t0, cands) == 2);
        Check("FindMatch: nothing within 6 h -> -1", NewItemsDedupe.FindMatch(K(mHd), t0, new List<(string[], DateTimeOffset)> { (K(m4k), t0.AddHours(-6.5)) }) == -1);
        Console.WriteLine(fails == 0 ? "ALL PASS" : fails + " FAILED");
        return fails == 0 ? 0 : 1;
    }
}
