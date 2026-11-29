using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace CoveHelper
{
    /// <summary>Tiny JSON reader (objects -> Dictionary, arrays -> List, numbers -> double) for the GitHub API.</summary>
    internal sealed class MiniJson
    {
        private readonly string _s; private int _i;
        private MiniJson(string s) { _s = s; }
        public static object Parse(string s) { var p = new MiniJson(s); var v = p.Value(); return v; }

        private void Ws() { while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++; }
        private object Value()
        {
            Ws();
            if (_i >= _s.Length) throw new FormatException("unexpected end of JSON");
            var c = _s[_i];
            if (c == '{') return Obj();
            if (c == '[') return Arr();
            if (c == '"') return Str();
            if (Lit("true")) return true;
            if (Lit("false")) return false;
            if (Lit("null")) return null;
            return Num();
        }
        private bool Lit(string w)
        {
            if (string.CompareOrdinal(_s, _i, w, 0, w.Length) == 0) { _i += w.Length; return true; }
            return false;
        }
        private Dictionary<string, object> Obj()
        {
            var d = new Dictionary<string, object>(StringComparer.Ordinal); _i++;
            Ws(); if (_s[_i] == '}') { _i++; return d; }
            while (true)
            {
                Ws(); var k = Str(); Ws();
                if (_s[_i++] != ':') throw new FormatException("expected ':'");
                d[k] = Value(); Ws();
                var c = _s[_i++];
                if (c == '}') return d;
                if (c != ',') throw new FormatException("expected ',' or '}'");
            }
        }
        private List<object> Arr()
        {
            var l = new List<object>(); _i++;
            Ws(); if (_s[_i] == ']') { _i++; return l; }
            while (true)
            {
                l.Add(Value()); Ws();
                var c = _s[_i++];
                if (c == ']') return l;
                if (c != ',') throw new FormatException("expected ',' or ']'");
            }
        }
        private string Str()
        {
            if (_s[_i] != '"') throw new FormatException("expected string");
            _i++; var sb = new StringBuilder();
            while (true)
            {
                var c = _s[_i++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                c = _s[_i++];
                switch (c)
                {
                    case 'n': sb.Append('\n'); break;
                    case 't': sb.Append('\t'); break;
                    case 'r': sb.Append('\r'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'u': sb.Append((char)Convert.ToInt32(_s.Substring(_i, 4), 16)); _i += 4; break;
                    default: sb.Append(c); break;
                }
            }
        }
        private double Num()
        {
            var st = _i;
            while (_i < _s.Length && "+-0123456789.eE".IndexOf(_s[_i]) >= 0) _i++;
            if (st == _i) throw new FormatException("bad JSON at " + st);
            return double.Parse(_s.Substring(st, _i - st), CultureInfo.InvariantCulture);
        }
    }
}
