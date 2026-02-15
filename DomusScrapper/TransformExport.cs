using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using System.Globalization;

namespace DomusScrapper
{
    public static partial class DomusScraper
    {
        private static bool TryParseCountOverUnderPlayerLine(
    string label,
    out string playerLineKey,   // "TRE JOHNSON - 1.5"
    out string countKey,        // "1+", "2+"
    out string ouKey            // "O" or "U"
)
        {
            playerLineKey = "";
            countKey = "";
            ouKey = "";

            label = (label ?? "").Trim();
            if (label.Length < 8) return false;

            // Expected: "1 + OVER (TRE JOHNSON/1.5)"
            // Also:     "2 + UNDER (TRE JOHNSON/1.5)" (just in case)
            var m = Regex.Match(label, @"^\s*(\d+)\s*\+\s*(OVER|UNDER)\s*\((.+?)\/(.+?)\)\s*$",
                RegexOptions.IgnoreCase);

            if (!m.Success) return false;

            var n = m.Groups[1].Value.Trim();
            var ou = m.Groups[2].Value.Trim().ToUpperInvariant();
            var player = m.Groups[3].Value.Trim();
            var line = m.Groups[4].Value.Trim();

            if (string.IsNullOrWhiteSpace(n) || string.IsNullOrWhiteSpace(player) || string.IsNullOrWhiteSpace(line))
                return false;

            countKey = n + "+";
            ouKey = (ou == "UNDER") ? "U" : "O";
            playerLineKey = $"{player} - {line}";
            return true;
        }




        private static async Task TransformAndExportAsync(
  string fileName,
  List<MatchData> matches,
  string sport,
  string league)
        {
            var transformed = matches.Select(m =>
            {
                bool isIceHockey = fileName.Contains("Hockey su ghiaccio", StringComparison.OrdinalIgnoreCase)
                                || fileName.Contains("Ice Hockey", StringComparison.OrdinalIgnoreCase)
                                || fileName.Contains("Ice-Hockey", StringComparison.OrdinalIgnoreCase);

                bool isAmericanFootball = fileName.Contains("Football Americano", StringComparison.OrdinalIgnoreCase) ||
                                          fileName.Contains("American Football", StringComparison.OrdinalIgnoreCase);
                bool isBaseball = fileName.Contains("Baseball", StringComparison.OrdinalIgnoreCase);

                bool isSoccer = fileName.Contains("Calcio", StringComparison.OrdinalIgnoreCase) ||
                                fileName.Contains("Soccer", StringComparison.OrdinalIgnoreCase);
                bool isBasket = fileName.Contains("Pallacanestro", StringComparison.OrdinalIgnoreCase) ||
                                fileName.Contains("Basket", StringComparison.OrdinalIgnoreCase);
                bool isTennis = fileName.Contains("Tennis", StringComparison.OrdinalIgnoreCase);
                bool isRugby = fileName.Contains("Rugby", StringComparison.OrdinalIgnoreCase);

                var oddsOut = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

                static bool TryNum(string s, out decimal d) =>
                    decimal.TryParse((s ?? "").Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out d);
                static object NumOrRawAF(string s) => TryNum(s, out var d) ? d : s;

                // Base odds
                foreach (var kv in m.Odds ?? Enumerable.Empty<KeyValuePair<string, string>>())
                {
                    var key = kv.Key?.Trim() ?? "";
                    var up = key.ToUpperInvariant();

                    if (up == "UNDER" || up == "OVER") continue;

                    if (isAmericanFootball)
                    {
                        // ✅ AF must NEVER expose X
                        if (up == "X") continue;

                        oddsOut[key] = NumOrRawAF(kv.Value);
                    }

                    else if (up == "GOAL" || up == "GOL")
                    {
                        oddsOut["GG"] = TryNum(kv.Value, out var d1) ? d1 : kv.Value;

                    }
                    else if (up == "NOGOAL" || up == "NOGOL")
                    {
                        oddsOut["NG"] = TryNum(kv.Value, out var d2) ? d2 : kv.Value;

                    }
                    else
                    {
                        if (decimal.TryParse(kv.Value?.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var num))
                            oddsOut[key] = num;
                        else
                            oddsOut[key] = kv.Value;
                    }
                }

                // --------- O/U section (Prototype-A-compatible for Basketball) ---------
                // Build nested O/U from OUTotals (lines -> { U, O })
                var ouOut = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in m.OUTotals ?? new())
                {
                    var inner = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

                    if (kv.Value.TryGetValue("UNDER", out var u))
                        inner["U"] = TryNum(u, out var du) ? du : u;

                    if (kv.Value.TryGetValue("OVER", out var o))
                        inner["O"] = TryNum(o, out var do_) ? do_ : o;

                    if (inner.Count > 0) ouOut[kv.Key] = inner;

                }

if (isBasket || isBaseball || isTennis || isSoccer || isAmericanFootball || isIceHockey || isRugby)
                {
                    if (ouOut.Count > 0) oddsOut["O/U"] = ouOut;
                }
           else
{
    var (uBest, oBest) = PickBestOU(m.OUTotals);

    var bestOut = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

    if (uBest != null)
        bestOut["U"] = isAmericanFootball ? NumOrRawAF(uBest)
                                          : (TryNum(uBest, out var du) ? du : uBest);

    if (oBest != null)
        bestOut["O"] = isAmericanFootball ? NumOrRawAF(oBest)
                                          : (TryNum(oBest, out var do_) ? do_ : oBest);

    if (bestOut.Count > 0)
        oddsOut["O/U"] = new Dictionary<string, object>
        {
            ["BEST"] = bestOut
        };
}



// ✅ Domus Soccer: convert flat UN/OV into nested O/U 2.5
if (isSoccer)
{
    string? un = null;
    string? ov = null;

    m.Odds?.TryGetValue("UN", out un);
    m.Odds?.TryGetValue("OV", out ov);

    if (!string.IsNullOrWhiteSpace(un) && !string.IsNullOrWhiteSpace(ov))
    {
        oddsOut["O/U"] = new Dictionary<string, object>
        {
            ["2.5"] = new Dictionary<string, object>
            {
                ["U"] = TryNum(un, out var du) ? du : un,
                ["O"] = TryNum(ov, out var do_) ? do_ : ov
            }
        };

        // ✅ remove duplicates
        oddsOut.Remove("UN");
        oddsOut.Remove("OV");

        Console.WriteLine($"[OU][SOCCER] Converted UN/OV → O/U 2.5 for {m.Teams}");
    }
}
                // {
                //     // Do NOT add flat UNDER/OVER for tennis (tennis uses nested "O/U")
                //     if (!isTennis)
                //     {
                //         var (uBest, oBest) = PickBestOU(m.OUTotals);
                //         if (uBest != null) oddsOut["UNDER"] = isAmericanFootball ? NumOrRawAF(uBest) : uBest;
                //         if (oBest != null) oddsOut["OVER"] = isAmericanFootball ? NumOrRawAF(oBest) : oBest;

                //         // soccer-only fallback (unchanged)
                //         if (!oddsOut.ContainsKey("UNDER") && !oddsOut.ContainsKey("OVER") && isSoccer)
                //         {
                //             string? uFlat = null, oFlat = null;
                //             m.Odds?.TryGetValue("UNDER", out uFlat);
                //             if (string.IsNullOrWhiteSpace(uFlat)) m.Odds?.TryGetValue("Under", out uFlat);
                //             m.Odds?.TryGetValue("OVER", out oFlat);
                //             if (string.IsNullOrWhiteSpace(oFlat)) m.Odds?.TryGetValue("Over", out oFlat);
                //             if (!string.IsNullOrWhiteSpace(uFlat)) oddsOut["UNDER"] = isAmericanFootball ? NumOrRawAF(uFlat) : uFlat;
                //             if (!string.IsNullOrWhiteSpace(oFlat)) oddsOut["OVER"] = isAmericanFootball ? NumOrRawAF(oFlat) : oFlat;
                //         }
                //     }
                // }

                // -----------------------------------------------------------------------

                // Handicap (1 2 + Handicap)
                var hOut = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in m.TTPlusHandicap ?? new())
                {
                    var inner = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                    if (kv.Value.TryGetValue("1", out var one)) inner["1"] = isAmericanFootball ? NumOrRawAF(one) : (TryNum(one, out var d1) ? d1 : one);
                    if (kv.Value.TryGetValue("2", out var two)) inner["2"] = isAmericanFootball ? NumOrRawAF(two) : (TryNum(two, out var d2) ? d2 : two);

                    if (inner.Count > 0) hOut[kv.Key] = inner;
                }
                if (hOut.Count > 0) oddsOut["1 2 + Handicap"] = hOut;
                // -------------------- Basketball GIOCATORE --------------------

                // --------------------------------------------------------------


                var sportCode = isAmericanFootball ? "americanfootball" :
                 isBaseball ? "baseball" :
                 isSoccer ? "soccer" :
                 isBasket ? "basket" :
                 isTennis ? "tennis" :
                 isRugby ? "rugby" :
                 isIceHockey ? "hockey" : "other";

                // ✅ Basket giocatori → Odds["GIOCATORE"] with only "O" (capital) and NO "u"
                // -------------------- Basketball GIOCATORE (Eurobet-like) --------------------
                if (isBasket && m.GiocatoreBasket != null && m.GiocatoreBasket.Count > 0)
                {
                    // Output: GIOCATORE -> MarketSlug -> TeamsString -> PlayerLineKey -> { "O": odd }
                    var gioOut = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

                    foreach (var marketKv in m.GiocatoreBasket)
                    {
                        var marketSlug = (marketKv.Key ?? "").Trim();
                        if (string.IsNullOrWhiteSpace(marketSlug)) continue;

                        // TeamsString -> (PlayerLineKey -> {O: odd})
                        var teamsOut = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

                        foreach (var teamsKv in marketKv.Value)
                        {
                            var teamsString = (teamsKv.Key ?? "").Trim();
                            if (string.IsNullOrWhiteSpace(teamsString)) continue;

                            var linesOut = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

                            foreach (var labelKv in teamsKv.Value)
                            {
                                var label = (labelKv.Key ?? "").Trim();

// labelKv.Value is now Dictionary<string,string>
var oddDict = labelKv.Value;

if (string.IsNullOrWhiteSpace(label) || oddDict == null || oddDict.Count == 0)
    continue;

// take first odd inside { "O": "1.14" }
var oddStr = oddDict.Values.FirstOrDefault()?.Trim();

if (string.IsNullOrWhiteSpace(oddStr))
    continue;


                                // Odd numeric if possible
                                object oddVal;
                                if (decimal.TryParse(oddStr.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var oddNum))
                                    oddVal = oddNum;
                                else
                                    oddVal = oddStr;

                                // ✅ Case 1: "1 + OVER (PLAYER/LINE)" / "2 + OVER (PLAYER/LINE)"
                                if (TryParseCountOverUnderPlayerLine(label, out var playerLineKeyCount, out var countKey, out var ouKey))
                                {
                                    // Ensure playerLineKey exists as dictionary
                                    if (!linesOut.TryGetValue(playerLineKeyCount, out var existingObj) ||
                                        existingObj is not Dictionary<string, object> countsMap)
                                    {
                                        countsMap = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                                        linesOut[playerLineKeyCount] = countsMap;
                                    }

                                    // Ensure countKey exists as dictionary
                                    if (!countsMap.TryGetValue(countKey, out var countObj) ||
                                        countObj is not Dictionary<string, object> ouMap)
                                    {
                                        ouMap = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                                        countsMap[countKey] = ouMap;
                                    }

                                    // Store O/U under this count
                                    ouMap[ouKey] = oddVal;
                                    continue;
                                }

                                // For old formats below, keep your previous behavior (single level)
                                var up = label.ToUpperInvariant();
                                var isOver = up.Contains("OVER");
                                var isUnder = up.Contains("UNDER");
                                var isYesNo = up.StartsWith("SI") || up.StartsWith("NO");

                                // ✅ accept "(PLAYER/LINE)" format too
                                var mPar = Regex.Match(label, @"^\((.+?)\/(.+?)\)$");
                                var isParenFormat = mPar.Success;

                                if (!isOver && !isUnder && !isYesNo && !isParenFormat)
                                    continue;

                                string playerLineKey = label;
                                string ouFlat = isUnder ? "U" : "O";

                                if (isParenFormat)
                                {
                                    playerLineKey = $"{mPar.Groups[1].Value.Trim()} - {mPar.Groups[2].Value.Trim()}";
                                }
                                else if (isOver || isUnder)
                                {
                                    // Extract inside (...) then split by '/'
                                    var open = label.IndexOf('(');
                                    var close = label.LastIndexOf(')');
                                    if (open >= 0 && close > open)
                                    {
                                        var inside = label.Substring(open + 1, close - open - 1).Trim();
                                        var parts = inside.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                                        if (parts.Length >= 2)
                                        {
                                            var player = parts[0].Trim();
                                            var line = parts[1].Trim();
                                            playerLineKey = $"{player} - {line}";
                                        }
                                        else
                                        {
                                            playerLineKey = inside;
                                        }
                                    }
                                }
                                else if (isYesNo)
                                {
                                    var m2 = Regex.Match(label, @"^(SI|NO)\s*\((.+?)\s*\((.+?)\)\)\s*$", RegexOptions.IgnoreCase);
                                    if (m2.Success)
                                    {
                                        var siNo = m2.Groups[1].Value.Trim().ToUpperInvariant();
                                        var player = m2.Groups[2].Value.Trim();
                                        playerLineKey = $"{siNo} - {player}";
                                    }
                                }

                                // Store as: "<PLAYER - LINE>": { "O"/"U": odd }
                                linesOut[playerLineKey] = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
                                {
                                    [ouFlat] = oddVal
                                };
                            }

                            if (linesOut.Count > 0)
                                teamsOut[teamsString] = linesOut;
                        }

                        if (teamsOut.Count > 0)
                            gioOut[marketSlug] = teamsOut;
                    }

                    if (gioOut.Count > 0)
                        oddsOut["GIOCATORE"] = gioOut;
                }
                // 🔍 DEBUG: verify GiocatoreCalcio BEFORE serialization
if (isSoccer)
{
    Console.WriteLine(
        $"[DEBUG][TRANSFORM] {m.Teams} GiocatoreCalcio = " +
        (m.GiocatoreCalcio == null
            ? "NULL"
            : $"COUNT={m.GiocatoreCalcio.Count}")
    );
}

                // ---------------------------------------------------------------------------
                // -------------------- Soccer GIOCATORE --------------------
                if (isSoccer && m.GiocatoreCalcio != null && m.GiocatoreCalcio.Count > 0)
                {
                    var gioOut = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

                    foreach (var marketKv in m.GiocatoreCalcio)
                    {
                        var marketSlug = (marketKv.Key ?? "").Trim();
                        if (string.IsNullOrWhiteSpace(marketSlug)) continue;

                        var teamsOut = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

                        foreach (var teamKv in marketKv.Value)
                        {
                            var teamName = (teamKv.Key ?? "").Trim();
                            if (string.IsNullOrWhiteSpace(teamName)) continue;

                            var playersOut = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

                            foreach (var playerKv in teamKv.Value)
                            {
                                var playerName = (playerKv.Key ?? "").Trim();
                                if (string.IsNullOrWhiteSpace(playerName)) continue;

                                var siNoOut = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

                              var siOut = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

// Domus Marcatore = SI only
foreach (var kv in playerKv.Value)
{
    var rawLabel = kv.Key?.Trim() ?? "";
    var oddStr   = kv.Value?.Trim() ?? "";

    if (!rawLabel.StartsWith("SI", StringComparison.OrdinalIgnoreCase))
        continue;

    if (decimal.TryParse(
            oddStr.Replace(",", "."),
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out var oddNum))
        siOut["SI"] = oddNum;
    else
        siOut["SI"] = oddStr;

    break; // only one SI exists
}

if (siOut.Count > 0)
    playersOut[playerName] = siOut;

                            }

                            if (playersOut.Count > 0)
                                teamsOut[teamName] = playersOut;
                        }

                        if (teamsOut.Count > 0)
                            gioOut[marketSlug] = teamsOut;
                    }

                    if (gioOut.Count > 0)
                        oddsOut["GIOCATORE"] = gioOut;
                }
if (isBasket)
    Console.WriteLine($"[DEBUG][BASKET] {m.Teams} OU={m.OUTotals.Count} HCP={m.TTPlusHandicap.Count}");


                return new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
                {
                    ["sport"] = sportCode,
                    ["Teams"] = m.Teams,
                    ["Bookmaker"] = "Domusbet",
                    ["League"] = league,
                    ["Odds"] = oddsOut,
                    ["scraped_at_utc"] = DateTime.UtcNow.ToString("O")
                };

            }).ToList();

            // POST
            // POST
            try
            {
                int posted = 0, failed = 0;

                foreach (var payload in transformed)
                {
                    string teams = payload.TryGetValue("Teams", out var tObj)
                        ? Convert.ToString(tObj) ?? "?"
                        : "?";

                    // optional: log payload size so you see "giocatore made it huge"
                    string payloadPreview = JsonSerializer.Serialize(payload);
                    Console.WriteLine($"[POST] {teams} payloadBytes={payloadPreview.Length}");

(bool ok, string respBody) =
    await PostJsonWithRetryAsync(POST_ENDPOINT, payload);
                    if (ok) posted++; else failed++;

                    Console.WriteLine($"{(ok ? "✅" : "❌")} [Marathonbet] {teams} → {respBody}");
                    await Task.Delay(250);
                }

                Console.WriteLine($"POST summary [Marathonbet]: {posted} ok, {failed} failed.");
            }
            catch (Exception ex)
            {
                Console.WriteLine("[POST] FAILED:\n" + ex);
                throw;
            }


            // Save JSON
            try
            {
                var jsonOptions = new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                };

                string jsonOutput = JsonSerializer.Serialize(transformed, jsonOptions);

                // log size + path to confirm it's actually happening
                Console.WriteLine($"[JSON] Writing file: {Path.GetFullPath(fileName)} bytes={jsonOutput.Length}");

                await File.WriteAllTextAsync(fileName, jsonOutput);

                Console.WriteLine($"\nOdds exported to {fileName}");
            }
            catch (Exception ex)
            {
                Console.WriteLine("[JSON WRITE] FAILED:\n" + ex);
                throw;
            }

        }


    }
}
