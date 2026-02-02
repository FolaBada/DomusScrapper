using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace DomusScrapper
{
    public static partial class DomusScraper
    {
  private static string StripDiacritics(string s)
        {
            var norm = s.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder();
            foreach (var c in norm)
            {
                var uc = CharUnicodeInfo.GetUnicodeCategory(c);
                if (uc != UnicodeCategory.NonSpacingMark) sb.Append(c);
            }
            return sb.ToString().Normalize(NormalizationForm.FormC);
        }

        private static string Canon(string s)
        {
            s = (s ?? "")
                .Replace('\u00A0', ' ')
                .Trim();

            s = Regex.Replace(s, @"\s*\(\d+\)\s*$", "");
            s = StripDiacritics(s).ToUpperInvariant();
            s = Regex.Replace(s, @"\s+", " ");
            return s;
        }
            private static string Norm(string s) =>
            (s ?? "").Trim().ToUpperInvariant()
                .Replace("À", "A").Replace("È", "E").Replace("É", "E")
                .Replace("Ì", "I").Replace("Ò", "O").Replace("Ù", "U");
        private static string? CanonicalFromTextOrHref(string text, string? href)
        {
            var c = Canon(text);

            // text match
            // text match
            if (CalcioSyn.Contains(c)) return "Calcio";
            if (BasketSyn.Contains(c)) return "Pallacanestro";
            if (TennisSyn.Contains(c)) return "Tennis";
            if (RugbySyn.Contains(c)) return "Rugby";
            if (AmericanFootballSyn.Contains(c)) return "Football Americano";
            if (BaseballSyn.Contains(c)) return "Baseball";
            if (IceHockeySyn.Contains(c)) return "Hockey su ghiaccio";             // <-- ADD

            // href match
            href = (href ?? "").ToLowerInvariant();
            if (CalcioHrefKeys.Any(k => href.Contains(k))) return "Calcio";
            if (BasketHrefKeys.Any(k => href.Contains(k))) return "Pallacanestro";
            if (TennisHrefKeys.Any(k => href.Contains(k))) return "Tennis";
            if (RugbyHrefKeys.Any(k => href.Contains(k))) return "Rugby";
            if (AmerFootballHrefKeys.Any(k => href.Contains(k))) return "Football Americano";
            if (BaseballHrefKeys.Any(k => href.Contains(k))) return "Baseball";
            if (IceHockeyHrefKeys.Any(k => href.Contains(k))) return "Hockey su ghiaccio";  // <-- ADD


            return null;
        }

        private static string MapAliasToSite(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            var L = s.Trim().ToUpperInvariant();
            if (L is "SOCCER" or "FOOTBALL" or "CALCIO") return "Calcio";
            if (L is "BASKET" or "BASKETBALL" or "PALLACANESTRO") return "Pallacanestro";
            if (L is "TENNIS") return "Tennis";
            if (L.StartsWith("RUGBY")) return "Rugby";
            if (L is "AMERICAN FOOTBALL" or "AMERICAN-FOOTBALL" or "FOOTBALL AMERICANO" or "NFL")
                return "Football Americano";
            if (L is "BASEBALL") return "Baseball";
            if (L is "BASEBALL") return "Baseball";
            if (L is "ICE-HOCKEY" or "ICE HOCKEY" or "HOCKEY SU GHIACCIO" or "HOCKEY")   // <-- ADD
                return "Hockey su ghiaccio";

            return s.Trim();

        }

        private static bool IsAllowedSiteLabel(string s)
        {
            var m = MapAliasToSite(s);
            return m is "Calcio" or "Pallacanestro" or "Tennis" or "Rugby" or "Football Americano" or "Baseball"
                   || m is "Hockey su ghiaccio"; // <-- ADD
        }

    
        private static bool IsAllowedSport(string label)
        {
            var L = Norm(label);
            return L is "CALCIO" or "SOCCER" or "FOOTBALL"
     or "TENNIS"
     or "PALLACANESTRO"
     or "RUGBY" or "RUGBY UNION" or "RUGBY LEAGUE"
     or "FOOTBALL AMERICANO" or "AMERICAN FOOTBALL" or "AMERICAN-FOOTBALL" or "NFL"
     or "BASEBALL"
     or "HOCKEY SU GHIACCIO" or "ICE HOCKEY" or "ICE-HOCKEY" or "HOCKEY"; // <-- ADD

        }

        private static List<string> ReorderToStart(List<string> labels, string? startSport)
        {
            if (labels.Count == 0) return labels;

            var preferred = new[] { "Calcio", "Pallacanestro", "Tennis", "Rugby", "Football Americano", "Baseball", "Hockey su ghiaccio" }; // <-- ADD

            string MapAlias(string s)
            {
                var L = s.Trim();
                if (L.Equals("Soccer", StringComparison.OrdinalIgnoreCase) ||
                    L.Equals("Football", StringComparison.OrdinalIgnoreCase)) return "Calcio";
                if (L.Equals("Basketball", StringComparison.OrdinalIgnoreCase)) return "Pallacanestro";
                if (L.StartsWith("Rugby", StringComparison.OrdinalIgnoreCase)) return "Rugby";
                if (L.Contains("AMERICAN", StringComparison.OrdinalIgnoreCase) || L.Contains("FOOTBALL AMERICANO", StringComparison.OrdinalIgnoreCase))
                    return "Football Americano";
                if (L.Equals("Baseball", StringComparison.OrdinalIgnoreCase)) return "Baseball";
                return L;
            }

            labels = labels
                .OrderBy(l =>
                {
                    var idx = Array.IndexOf(preferred, MapAlias(l));
                    return idx < 0 ? int.MaxValue : idx;
                })
                .ToList();

            if (!string.IsNullOrWhiteSpace(startSport))
            {
                var wanted = MapAlias(startSport);
                int idx = labels.FindIndex(l => l.Equals(wanted, StringComparison.OrdinalIgnoreCase));
                if (idx > 0) labels = labels.Skip(idx).Concat(labels.Take(idx)).ToList();
            }

            return labels;
        }
        private static readonly HashSet<string> CalcioSyn = new(StringComparer.OrdinalIgnoreCase)
        { "CALCIO", "SOCCER", "FOOTBALL" };

        private static readonly HashSet<string> BasketSyn = new(StringComparer.OrdinalIgnoreCase)
        { "BASKET", "BASKETBALL", "PALLACANESTRO" };

        private static readonly HashSet<string> TennisSyn = new(StringComparer.OrdinalIgnoreCase)
        { "TENNIS" };

        private static readonly HashSet<string> RugbySyn = new(StringComparer.OrdinalIgnoreCase)
        { "RUGBY", "RUGBY UNION", "RUGBY LEAGUE" };

        private static readonly HashSet<string> AmericanFootballSyn = new(StringComparer.OrdinalIgnoreCase)
        { "FOOTBALL AMERICANO", "AMERICAN FOOTBALL", "AMERICAN-FOOTBALL", "NFL" };

        private static readonly HashSet<string> BaseballSyn = new(StringComparer.OrdinalIgnoreCase)
        { "BASEBALL" };
        // Ice Hockey synonyms & href patterns
        private static readonly HashSet<string> IceHockeySyn = new(StringComparer.OrdinalIgnoreCase)
{ "HOCKEY SU GHIACCIO", "ICE HOCKEY", "ICE-HOCKEY", "HOCKEY" };

        private static readonly string[] IceHockeyHrefKeys = { "/hockey-su-ghiaccio", "/ice-hockey", "/hockey" };

        private static readonly string[] AmerFootballHrefKeys = { "/football-americano", "/american-football" };
        private static readonly string[] CalcioHrefKeys = { "/calcio", "/football", "/soccer" };
        private static readonly string[] BasketHrefKeys = { "/pallacanestro", "/basketball" };
        private static readonly string[] TennisHrefKeys = { "/tennis" };
        private static readonly string[] RugbyHrefKeys = { "/rugby" };
        private static readonly string[] BaseballHrefKeys = { "/baseball" };

    }
}
