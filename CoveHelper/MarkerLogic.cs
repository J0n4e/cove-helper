using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace CoveHelper
{
    /// <summary>Emby-free chapter view (MarkerType as int: 0 Chapter, 1 IntroStart, 2 IntroEnd, 3 CreditsStart).</summary>
    public sealed class ChapterLite
    {
        public string Name;
        public long Ticks;
        public int Type;
        public ChapterLite(string name, long ticks, int type) { Name = name; Ticks = ticks; Type = type; }
    }

    public sealed class MarkerGuess
    {
        public long? IntroStart, IntroEnd, CreditsStart;
    }

    /// <summary>Pure decisions of the Marker Filler (tested by tests/MarkerTest).</summary>
    public static class MarkerLogic
    {
        public const int Chapter = 0, IntroStart = 1, IntroEnd = 2, CreditsStart = 3;
        private const long TicksPerSecond = 10_000_000L;

        // Whole-word / phrase matches on the normalised chapter name (lower case, accents removed).
        private static readonly string[] IntroWords =
        {
            "intro", "introduction", "opening", "opening credits", "opening titles", "opening theme", "title sequence",
            "main title", "main titles", "vorspann", "generique de debut", "sigla", "sigla iniziale", "cabecera", "op"
        };
        private static readonly string[] CreditsWords =
        {
            "credits", "end credits", "closing credits", "outro", "ending", "ending credits", "end titles", "ed",
            "abspann", "nachspann", "generique", "generique de fin", "generico", "creditos", "titoli di coda", "sigla finale",
            "aftiteling", "napisy", "napisy koncowe", "титры", "финальные титры"
        };

        private const string Fold   = "àáâãäåèéêëìíîïòóôõöùúûüñçńśźżłąęœ";
        private const string FoldTo = "aaaaaaeeeeiiiiooooouuuuncnszzlaeo";

        public static string Normalize(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            var d = s.Trim().ToLowerInvariant();
            try { d = d.Normalize(NormalizationForm.FormD); } catch { }
            var b = new StringBuilder(d.Length);
            foreach (var c0 in d)
            {
                var cat = CharUnicodeInfo.GetUnicodeCategory(c0);
                if (cat == UnicodeCategory.NonSpacingMark) continue;
                // fold common accents ourselves (string.Normalize is a no-op in invariant-globalization mode)
                int k = Fold.IndexOf(c0);
                char c = k >= 0 ? FoldTo[k] : c0;
                b.Append(char.IsLetterOrDigit(c) ? c : ' ');
            }
            return " " + string.Join(" ", b.ToString().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)) + " ";
        }

        private static bool Has(string norm, string[] words) => words.Any(w => norm.Contains(" " + Normalize(w).Trim() + " "));
        public static bool IsIntroName(string name) { var n = Normalize(name); return n.Trim().Length > 0 && Has(n, IntroWords); }
        public static bool IsCreditsName(string name)
        {
            var n = Normalize(name);
            if (n.Trim().Length == 0) return false;
            // "opening credits" / "générique de début" are intros, not end credits
            if (Has(n, new[] { "opening", "opening credits", "generique de debut", "vorspann", "sigla iniziale" })) return false;
            return Has(n, CreditsWords);
        }

        /// <summary>Markers from chapter names. Only types the item does not have yet; positions sanity-checked.</summary>
        public static MarkerGuess FromChapterNames(IList<ChapterLite> chapters, long runtimeTicks)
        {
            var g = new MarkerGuess();
            if (chapters == null || runtimeTicks <= 60 * TicksPerSecond) return g;
            var plain = chapters.Where(c => c.Type == Chapter).OrderBy(c => c.Ticks).ToList();
            bool hasIntro = chapters.Any(c => c.Type == IntroStart || c.Type == IntroEnd);
            bool hasCredits = chapters.Any(c => c.Type == CreditsStart);

            if (!hasIntro)
            {
                for (int i = 0; i < plain.Count; i++)
                {
                    var c = plain[i];
                    if (!IsIntroName(c.Name) || c.Ticks > runtimeTicks * 0.35) continue;
                    long end = i + 1 < plain.Count ? plain[i + 1].Ticks : 0;
                    long len = end - c.Ticks;
                    if (end <= c.Ticks || len < 5 * TicksPerSecond || len > 5 * 60 * TicksPerSecond) continue;
                    g.IntroStart = c.Ticks; g.IntroEnd = end;
                    break;
                }
            }
            if (!hasCredits)
            {
                // last matching chapter in the second half, credits no longer than max(10 min, 25 % of the runtime)
                for (int i = plain.Count - 1; i >= 0; i--)
                {
                    var c = plain[i];
                    if (!IsCreditsName(c.Name)) continue;
                    long left = runtimeTicks - c.Ticks;
                    if (c.Ticks < runtimeTicks / 2 || left <= 0) continue;
                    if (left > Math.Max(10 * 60 * TicksPerSecond, runtimeTicks / 4)) continue;
                    g.CreditsStart = c.Ticks;
                    break;
                }
            }
            return g;
        }

        /// <summary>
        /// Credits start for an episode from its season siblings: needs ≥ 3 siblings with a credits marker,
        /// runtime within ±10 % of their median runtime; uses their median "seconds before the end".
        /// siblings = (runtimeTicks, creditsStartTicks).
        /// </summary>
        public static long? FromSeason(IList<KeyValuePair<long, long>> siblings, long runtimeTicks)
        {
            if (siblings == null || runtimeTicks <= 60 * TicksPerSecond) return null;
            var ok = siblings.Where(s => s.Key > 0 && s.Value > 0 && s.Value < s.Key && s.Key - s.Value < s.Key / 2).ToList();
            if (ok.Count < 3) return null;
            double medRun = Median(ok.Select(s => (double)s.Key));
            if (Math.Abs(runtimeTicks - medRun) > medRun * 0.10) return null;
            // siblings must agree too: only those within ±10 % of the median runtime count
            var near = ok.Where(s => Math.Abs(s.Key - medRun) <= medRun * 0.10).ToList();
            if (near.Count < 3) return null;
            double lead = Median(near.Select(s => (double)(s.Key - s.Value)));
            long start = runtimeTicks - (long)lead;
            if (start < runtimeTicks / 2 || start >= runtimeTicks) return null;
            return start;
        }

        public static double Median(IEnumerable<double> xs)
        {
            var a = xs.OrderBy(x => x).ToArray();
            if (a.Length == 0) return 0;
            return a.Length % 2 == 1 ? a[a.Length / 2] : (a[a.Length / 2 - 1] + a[a.Length / 2]) / 2.0;
        }

        /// <summary>Adds marker entries (sorted by position). Returns the new list.</summary>
        public static List<ChapterLite> Insert(IEnumerable<ChapterLite> chapters, IEnumerable<ChapterLite> markers)
            => chapters.Concat(markers).OrderBy(c => c.Ticks).ThenBy(c => c.Type).ToList();
    }
}
