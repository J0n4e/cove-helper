using System;
using System.Collections.Generic;
using System.Linq;

namespace CoveHelper
{
    /// <summary>The facts the deduplication needs about one library item. No Emby types, so it can be unit-tested.</summary>
    public sealed class MediaIdentity
    {
        public string Type;            // "Movie", "Episode", "Series"
        public string Name;
        public int? Year;
        public Dictionary<string, string> ProviderIds;       // item's own (Imdb/Tmdb/Tvdb)
        public string SeriesName;
        public Dictionary<string, string> SeriesProviderIds; // episodes: the series' ids
        public int? SeasonNumber;
        public int? EpisodeNumber;
    }

    /// <summary>Pure deduplication rules for "New Items". Two items are the same media when they share any key.</summary>
    public static class NewItemsDedupe
    {
        public static readonly TimeSpan Window = TimeSpan.FromHours(6);
        private static readonly string[] Providers = { "Imdb", "Tmdb", "Tvdb" };

        private static string Norm(string s) => (s ?? "").Trim().ToLowerInvariant();

        private static IEnumerable<string> ProviderKeys(Dictionary<string, string> ids)
        {
            if (ids == null) yield break;
            foreach (var p in Providers)
            {
                var v = ids.FirstOrDefault(kv => string.Equals(kv.Key, p, StringComparison.OrdinalIgnoreCase)).Value;
                if (!string.IsNullOrWhiteSpace(v)) yield return p.ToLowerInvariant() + "=" + Norm(v);
            }
        }

        /// <summary>All identity keys of an item. Sharing ANY key = same media.</summary>
        public static string[] Keys(MediaIdentity m)
        {
            var keys = new List<string>();
            var type = Norm(m.Type);
            if (type == "episode")
            {
                var se = m.SeasonNumber.HasValue && m.EpisodeNumber.HasValue ? m.SeasonNumber.Value + "x" + m.EpisodeNumber.Value : null;
                if (se != null)
                {
                    foreach (var k in ProviderKeys(m.SeriesProviderIds)) keys.Add("episode|" + k + "|" + se);
                    if (!string.IsNullOrWhiteSpace(m.SeriesName)) keys.Add("episode|name=" + Norm(m.SeriesName) + "|" + se);
                }
                else
                {
                    // No numbers: only the episode's own ids, else series + episode name.
                    foreach (var k in ProviderKeys(m.ProviderIds)) keys.Add("episode|" + k);
                    if (!string.IsNullOrWhiteSpace(m.Name)) keys.Add("episode|name=" + Norm(m.SeriesName) + "|" + Norm(m.Name) + "|" + m.Year);
                }
            }
            else
            {
                foreach (var k in ProviderKeys(m.ProviderIds)) keys.Add(type + "|" + k);
                if (!string.IsNullOrWhiteSpace(m.Name)) keys.Add(type + "|name=" + Norm(m.Name) + "|" + m.Year);
            }
            return keys.Distinct().ToArray();
        }

        public static bool Same(string[] a, string[] b) => a != null && b != null && a.Intersect(b).Any();

        /// <summary>Index of the first candidate (added within <see cref="Window"/> of <paramref name="when"/>) with the same media, else -1.</summary>
        public static int FindMatch(string[] keys, DateTimeOffset when, IList<(string[] Keys, DateTimeOffset When)> candidates)
        {
            for (int i = 0; i < candidates.Count; i++)
            {
                if ((when - candidates[i].When).Duration() > Window) continue;
                if (Same(keys, candidates[i].Keys)) return i;
            }
            return -1;
        }
    }
}
