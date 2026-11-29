using System;
using System.Text.RegularExpressions;

namespace CoveHelper
{
    /// <summary>X.Y.Z or X.Y.Z-beta.N. A beta sorts before the final release of the same X.Y.Z.</summary>
    public sealed class SemVer : IComparable<SemVer>
    {
        public int Major, Minor, Patch;
        /// <summary>0 = final release, otherwise the beta number.</summary>
        public int Beta;
        public bool IsBeta => Beta > 0;

        private static readonly Regex Rx = new Regex(@"^v?(\d+)\.(\d+)(?:\.(\d+))?(?:-beta\.?(\d+))?$", RegexOptions.IgnoreCase);

        public static SemVer Parse(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            s = s.Trim();
            var plus = s.IndexOf('+');
            if (plus >= 0) s = s.Substring(0, plus);
            var m = Rx.Match(s);
            if (!m.Success) return null;
            var v = new SemVer
            {
                Major = int.Parse(m.Groups[1].Value),
                Minor = int.Parse(m.Groups[2].Value),
                Patch = m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0,
                Beta = m.Groups[4].Success ? int.Parse(m.Groups[4].Value) : 0
            };
            if (m.Groups[4].Success && v.Beta == 0) v.Beta = 1;
            return v;
        }

        public SemVer Base => new SemVer { Major = Major, Minor = Minor, Patch = Patch };

        public int CompareTo(SemVer o)
        {
            if (o == null) return 1;
            int c;
            if ((c = Major.CompareTo(o.Major)) != 0) return c;
            if ((c = Minor.CompareTo(o.Minor)) != 0) return c;
            if ((c = Patch.CompareTo(o.Patch)) != 0) return c;
            if (Beta == o.Beta) return 0;
            if (Beta == 0) return 1;      // final > beta
            if (o.Beta == 0) return -1;
            return Beta.CompareTo(o.Beta);
        }

        public override string ToString() => Major + "." + Minor + "." + Patch + (Beta > 0 ? "-beta." + Beta : "");
    }
}
