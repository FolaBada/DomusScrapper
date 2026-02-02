using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Playwright;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;



namespace DomusScrapper
{
    public static partial class DomusScraper
    {
        private static async Task<List<(string siNo, string player, string team, string odd)>> ExtractAutogoalGiocatoreOddsAsync(IPage page)
        {
            var results = new List<(string siNo, string player, string team, string odd)>();

            try
            {
                // After clicking the first fixture row, the extra market area appears lower on the page.
                // Scroll down a bit to make sure it renders.
                for (int i = 0; i < 8; i++)
                {
                    await page.Mouse.WheelAsync(0, 700);
                    await page.WaitForTimeoutAsync(200);
                }

                // The odds you showed live under: .tabella-quote-extra.show ... .quota-con-nome
                var oddsLoc = page.Locator("div.tabella-quote-extra.show div.quota.quota-con-nome");
                await oddsLoc.First.WaitForAsync(new() { Timeout = 7000 }); // fail-safe wait

                // Some pages lazy-load; keep scrolling until count stops increasing (max loops)
                int lastCount = -1;
                for (int pass = 0; pass < 12; pass++)
                {
                    int c = 0;
                    try { c = await oddsLoc.CountAsync(); } catch { c = 0; }

                    if (c == lastCount) break;
                    lastCount = c;

                    await page.Mouse.WheelAsync(0, 900);
                    await page.WaitForTimeoutAsync(250);
                }

                int count = await oddsLoc.CountAsync();

                for (int i = 0; i < count; i++)
                {
                    var item = oddsLoc.Nth(i);

                    string label = "";
                    string odd = "";

                    try
                    {
                        // structure: <span>SI (Player (Team))</span><span>30.00</span>
                        label = (await item.Locator("span").Nth(0).InnerTextAsync()).Trim();
                        odd = (await item.Locator("span").Nth(1).InnerTextAsync()).Trim();
                    }
                    catch
                    {
                        continue;
                    }

                    // Parse: "SI (Parrott Troy (AZ Alkmaar))"
                    var m = Regex.Match(label, @"^(SI|NO)\s*\((.+?)\s*\((.+?)\)\)\s*$",
                        RegexOptions.IgnoreCase);

                    if (!m.Success) continue;

                    var siNo = m.Groups[1].Value.Trim().ToUpperInvariant(); // SI/NO
                    var player = m.Groups[2].Value.Trim();
                    var team = m.Groups[3].Value.Trim();

                    results.Add((
                        siNo: m.Groups[1].Value.Trim().ToUpperInvariant(),
                        player: m.Groups[2].Value.Trim(),
                        team: m.Groups[3].Value.Trim(),
                        odd: odd.Trim()
                    ));
                }

                Console.WriteLine($"[Autogoal Giocatore] Extracted {results.Count} odds:");
                foreach (var r in results)
                    Console.WriteLine($"  - {r.siNo} | {r.player} | {r.team} | {r.odd}");
            }
            catch (Exception ex)
            {
                // IMPORTANT: never break the league loop
                Console.WriteLine("[Autogoal Giocatore] Extract failed: " + ex.Message);
            }

            return results;
        }


        private static async Task<List<MatchData>> ExtractOddsAsync(IPage page, string fileName, bool deferPostAndSave = false)
        {
            Console.WriteLine("Extracting odds...");

            var matchesList = new List<MatchData>();
            var matchContainers = page.Locator(".tabellaQuoteSquadre");
            int matchCount = await matchContainers.CountAsync();
            Console.WriteLine("Fixtures loading...");

            int validMatchCount = 0;

            for (int i = 0; i < matchCount; i++)
            {
                var match = matchContainers.Nth(i);

                // Scroll into view
                try
                {
                    await page.EvaluateAsync(@"(index) => {
                const container = document.querySelector('#primo-blocco-sport');
                const matches = container?.querySelectorAll('.tabellaQuoteSquadre');
                if (matches && matches[index]) {
                    matches[index].scrollIntoView({behavior: 'instant', block: 'center'});
                }
            }", i);
                    await page.WaitForTimeoutAsync(500);
                }
                catch { }

                // ---- Teams ----
                string teamNames = "Unknown Teams";
                var teams = new List<string>();
                try
                {
                    var bolds = await match.Locator("p.font-weight-bold").AllInnerTextsAsync();
                    foreach (var t in bolds)
                    {
                        var cleaned = (t ?? "").Replace('\u00A0', ' ').Trim();
                        if (string.IsNullOrWhiteSpace(cleaned)) continue;
                        var norm = Regex.Replace(cleaned, @"\s+", " ");
                        if (norm.Equals("vs", StringComparison.OrdinalIgnoreCase)) continue;
                        teams.Add(norm);
                        if (teams.Count == 2) break;
                    }
                }
                catch { }

                if (teams.Count < 2)
                {
                    try
                    {
                        var a = match.Locator("a");
                        if (await a.CountAsync() > 0)
                        {
                            var href = await a.First.GetAttributeAsync("href");
                            if (!string.IsNullOrWhiteSpace(href))
                            {
                                var last = (href.Split('/').LastOrDefault() ?? "").Replace("-", " ");
                                var parts = Regex.Split(last, @"\bvs\b", RegexOptions.IgnoreCase)
                                                 .Select(p => Regex.Replace(p.Trim(), @"\s+", " "))
                                                 .Where(p => !string.IsNullOrWhiteSpace(p))
                                                 .ToList();
                                if (parts.Count >= 2)
                                    teams = new List<string> { parts[0], parts[1] };
                            }
                        }
                    }
                    catch { }
                }

                if (teams.Count != 2) continue;
                teamNames = $"{teams[0]} vs {teams[1]}";
                validMatchCount++;
                Console.WriteLine($"\nProcessing match: {teamNames}");

                // ---- Base odds from THIS row’s grid ----
                var odds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                bool isAmericanFootball = fileName.Contains("Football Americano", StringComparison.OrdinalIgnoreCase)
                                       || fileName.Contains("American Football", StringComparison.OrdinalIgnoreCase);
                bool isBaseball = fileName.Contains("Baseball", StringComparison.OrdinalIgnoreCase);

                bool isSoccer = fileName.Contains("Calcio", StringComparison.OrdinalIgnoreCase)
                             || fileName.Contains("Soccer", StringComparison.OrdinalIgnoreCase);
                bool isBasket = fileName.Contains("Pallacanestro", StringComparison.OrdinalIgnoreCase)
                             || fileName.Contains("Basket", StringComparison.OrdinalIgnoreCase);
                bool isTennis = fileName.Contains("Tennis", StringComparison.OrdinalIgnoreCase);
                bool isRugby = fileName.Contains("Rugby", StringComparison.OrdinalIgnoreCase);
                bool isHockey = fileName.Contains("Hockey su ghiaccio", StringComparison.OrdinalIgnoreCase)
                             || fileName.Contains("Ice Hockey", StringComparison.OrdinalIgnoreCase)
                             || fileName.Contains("Ice-Hockey", StringComparison.OrdinalIgnoreCase);

                try
                {
                    var rowForOdds = match.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First;

                    // Keep row centered ONLY for AF (others untouched)
                    if (isAmericanFootball)
                        await KeepInViewAsync(page, rowForOdds);

                    var oddsElements = rowForOdds.Locator("div.gridInterernaQuotazioni > div.contenitoreSingolaQuota");
                    if (await oddsElements.CountAsync() == 0)
                        oddsElements = rowForOdds.Locator("div.tabellaQuoteNew > div.contenitoreSingolaQuota");

                    int oddsCount = await oddsElements.CountAsync();
                    for (int j = 0; j < oddsCount; j++)
                    {
                        var oddElement = oddsElements.Nth(j);
                        try
                        {
                            string label = (await oddElement.Locator(".titoloQuotazione").InnerTextAsync()).Trim();
                            string value = (await oddElement.Locator(".tipoQuotazione_1").InnerTextAsync()).Trim();
                            if (string.IsNullOrWhiteSpace(label) || string.IsNullOrWhiteSpace(value)) continue;

                            if (isRugby)
                            {
                                if (label.Equals("1", StringComparison.OrdinalIgnoreCase) ||
                                    label.Equals("X", StringComparison.OrdinalIgnoreCase) ||
                                    label.Equals("2", StringComparison.OrdinalIgnoreCase))
                                {
                                    if (!odds.ContainsKey(label)) odds[label] = value;
                                }
                            }
                            else if (isSoccer)
                            {
                                odds[label] = value;
                            }
                          else if (isAmericanFootball)
{
    // ✅ AF has ONLY 1 and 2 (NO X)
    if (label.Equals("1", StringComparison.OrdinalIgnoreCase) ||
        label.Equals("2", StringComparison.OrdinalIgnoreCase))
    {
        if (!odds.ContainsKey(label)) odds[label] = value;
    }
}

                            else if (isBaseball)
                            {
                                if (label.Equals("1", StringComparison.OrdinalIgnoreCase) ||
                                    label.Equals("2", StringComparison.OrdinalIgnoreCase))
                                {
                                    if (!odds.ContainsKey(label)) odds[label] = value;
                                }
                            }
                            else if (isHockey)
                            {
                                if (label.Equals("1", StringComparison.OrdinalIgnoreCase) ||
                                    label.Equals("2", StringComparison.OrdinalIgnoreCase))
                                {
                                    if (!odds.ContainsKey(label)) odds[label] = value;
                                }
                            }
                            else
                            {
                                if (label.Equals("1", StringComparison.OrdinalIgnoreCase) ||
                                    label.Equals("2", StringComparison.OrdinalIgnoreCase))
                                {
                                    if (!odds.ContainsKey(label)) odds[label] = value;
                                }
                            }
                        }
                        catch { }
                    }

                    if (isSoccer)
                    {
                        if (odds.TryGetValue("GOL", out var g) && !odds.ContainsKey("GOAL")) odds["GOAL"] = g;
                        if (odds.TryGetValue("NOGOL", out var ng) && !odds.ContainsKey("NOGOAL")) odds["NOGOAL"] = ng;
                    }
                }
                catch { }

                if (isSoccer)
                {
                    string[] wanted = { "1", "X", "2", "1X", "12", "X2", "UNDER", "OVER", "GOAL", "NOGOAL", "GOL", "NOGOL" };

                    try
                    {
                        var need = wanted.Where(k => !odds.ContainsKey(k)).ToArray();
                        if (need.Length > 0)
                        {
                            var rowForOdds = match.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First;
                            string json = await rowForOdds.EvaluateAsync<string>(@"(root, wanted) => {
                        const WANT = new Set((wanted||[]).map(s => (s||'').toString().trim().toUpperCase()));
                        const out = {};
                        const cells = root.querySelectorAll('div.tabellaQuoteNew .contenitoreSingolaQuota');
                        for (const cell of cells) {
                            const k = (cell.querySelector('.titoloQuotazione')?.textContent || '').trim().toUpperCase();
                            const v = (cell.querySelector('.tipoQuotazione_1')?.textContent || '').trim();
                            if (!k || !v) continue;
                            if (WANT.has(k)) out[k] = v;
                        }
                        return JSON.stringify(out);
                    }", need);

                            using var doc = JsonDocument.Parse(json);
                            foreach (var kv in doc.RootElement.EnumerateObject())
                            {
                                var key = kv.Name;
                                var val = kv.Value.GetString() ?? "";
                                if (!string.IsNullOrWhiteSpace(val) && !odds.ContainsKey(key))
                                    odds[key] = val;
                            }
                        }

                        if (odds.TryGetValue("GOL", out var g) && !odds.ContainsKey("GOAL")) odds["GOAL"] = g;
                        if (odds.TryGetValue("NOGOL", out var ng) && !odds.ContainsKey("NOGOAL")) odds["NOGOAL"] = ng;
                    }
                    catch { }
                }

                // Containers for optional nested markets
                var hcp = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
                var ou = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

                // (Existing extractions for Tennis/Basket unchanged)
                bool doTennisExtractions = isTennis;
                bool doBasketExtractions = isBasket;

                if (doTennisExtractions || doBasketExtractions)
                {
                    var row = match.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First;
                    var buttons = row.Locator("button.dropdown-toggle");
                    int btnCount = 0; try { btnCount = await buttons.CountAsync(); } catch { }

                    static async Task CloseMenuAsync(ILocator btn)
                    { try { await btn.ClickAsync(new() { Force = true, Timeout = 500 }); } catch { } }

                    // 1) FIRST BUTTON → expected O/U
                    if (btnCount >= 1)
                    {
                        var btnOU = buttons.Nth(0);
                        try
                        {
                            if (await btnOU.IsEnabledAsync(new() { Timeout = 500 }))
                            {
                                await btnOU.ScrollIntoViewIfNeededAsync();
                                await btnOU.ClickAsync(new() { Timeout = 1500 });

                                await page.WaitForSelectorAsync(".dropdown-menu.show .lista-quote",
                                    new() { State = WaitForSelectorState.Visible, Timeout = 1000 });
                                await page.WaitForTimeoutAsync(120);

                                var ouTuples = await ParseNearestOUTotalMenuAsync(page, btnOU);
                                if (ouTuples != null && ouTuples.Count > 0)
                                {
                                    foreach (var (raw, under, over) in ouTuples)
                                    {
                                        var line = NormalizeOUTotalLine(raw);
                                        if (string.IsNullOrWhiteSpace(line)) continue;
                                        var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                                        if (!string.IsNullOrWhiteSpace(under)) sides["UNDER"] = under.Trim();
                                        if (!string.IsNullOrWhiteSpace(over)) sides["OVER"] = over.Trim();
                                        if (sides.Count > 0) ou[line] = sides;
                                    }
                                }
                                await CloseMenuAsync(btnOU);
                            }
                        }
                        catch { }
                    }

                    // 2) SECOND BUTTON → expected TT+
                    if (btnCount >= 2)
                    {
                        var btnTT = buttons.Nth(1);
                        try
                        {
                            if (await btnTT.IsEnabledAsync(new() { Timeout = 500 }))
                            {
                                await btnTT.ScrollIntoViewIfNeededAsync();
                                await btnTT.ClickAsync(new() { Timeout = 1500 });

                                await page.WaitForSelectorAsync(".dropdown-menu.show .lista-quote.colonne-3, .dropdown-menu.show .lista-quote",
                                    new() { State = WaitForSelectorState.Visible, Timeout = 1000 });
                                await page.WaitForTimeoutAsync(120);

                                var ttTuples = await ParseNearestTTMenuAsync(page, btnTT);
                                if (ttTuples is { Count: > 0 })
                                {
                                    foreach (var (raw, one, two) in ttTuples)
                                    {
                                        var line = NormalizeHcpLine(raw);
                                        if (string.IsNullOrWhiteSpace(line)) continue;
                                        var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                                        if (!string.IsNullOrWhiteSpace(one)) sides["1"] = one.Trim();
                                        if (!string.IsNullOrWhiteSpace(two)) sides["2"] = two.Trim();
                                        if (sides.Count > 0) hcp[line] = sides;
                                    }
                                }
                                await CloseMenuAsync(btnTT);
                            }
                        }
                        catch { }
                    }
                }

                // ---- Log & collect ----
                string baseOdds = odds.Count > 0 ? string.Join(" | ", odds.Select(o => $"{o.Key}: {o.Value}")) : "No odds available";
                string hcpSummary = BuildHcpSummary(hcp);
                string ouSummary = BuildOUSummary(ou);

                Console.WriteLine($"Match: {teamNames}");
                Console.WriteLine(
                    "Odds: " + baseOdds +
                    (string.IsNullOrWhiteSpace(ouSummary) ? "" : $" | O/U: {ouSummary}") +
                    (string.IsNullOrWhiteSpace(hcpSummary) ? " | T/T + Handicap: -" : $" | T/T + Handicap: {hcpSummary}")
                );

                // ✅ Soccer: force O/U 2.5 into OUTotals using the flat grid UNDER/OVER
                // This keeps your JSON output consistent: Odds -> "O/U" -> "2.5" -> {U,O}
                // and does NOT touch giocatore flow.
                if (isSoccer)
                {
                    // If OUTotals was never populated via dropdowns, fill it using the base row UNDER/OVER.
                    odds.TryGetValue("UNDER", out var uFlat);
                    odds.TryGetValue("OVER", out var oFlat);

                    // Sometimes keys are not fully uppercase depending on scrape
                    if (string.IsNullOrWhiteSpace(uFlat)) odds.TryGetValue("Under", out uFlat);
                    if (string.IsNullOrWhiteSpace(oFlat)) odds.TryGetValue("Over", out oFlat);

                    if (!string.IsNullOrWhiteSpace(uFlat) || !string.IsNullOrWhiteSpace(oFlat))
                    {
                        if (!ou.ContainsKey("2.5"))
                            ou["2.5"] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                        if (!string.IsNullOrWhiteSpace(uFlat))
                            ou["2.5"]["UNDER"] = uFlat.Trim();

                        if (!string.IsNullOrWhiteSpace(oFlat))
                            ou["2.5"]["OVER"] = oFlat.Trim();
                    }
                }


                matchesList.Add(new MatchData
                {
                    Teams = teamNames,
                    Odds = odds,
                    TTPlusHandicap = hcp,
                    OUTotals = ou
                });
            }

            Console.WriteLine($"\n Fixtures loaded: {validMatchCount} matches found.");

            // Transform Marathonbet scrape → JSON
            var transformed = matchesList.Select(m =>
            {
                bool isAmericanFootball =
                    fileName.Contains("Football Americano", StringComparison.OrdinalIgnoreCase) ||
                    fileName.Contains("American Football", StringComparison.OrdinalIgnoreCase);
                bool isBaseball =
                    fileName.Contains("Baseball", StringComparison.OrdinalIgnoreCase);

                bool isSoccer =
                    fileName.Contains("Calcio", StringComparison.OrdinalIgnoreCase) ||
                    fileName.Contains("Soccer", StringComparison.OrdinalIgnoreCase);
                bool isBasket =
                    fileName.Contains("Pallacanestro", StringComparison.OrdinalIgnoreCase) ||
                    fileName.Contains("Basket", StringComparison.OrdinalIgnoreCase);
                bool isTennis =
                    fileName.Contains("Tennis", StringComparison.OrdinalIgnoreCase);
                bool isRugby =
                    fileName.Contains("Rugby", StringComparison.OrdinalIgnoreCase);
                bool isIceHockey = fileName.Contains("Hockey su ghiaccio", StringComparison.OrdinalIgnoreCase)
                || fileName.Contains("Ice Hockey", StringComparison.OrdinalIgnoreCase)
                || fileName.Contains("Ice-Hockey", StringComparison.OrdinalIgnoreCase);

                var oddsOut = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

                static bool TryNum(string s, out decimal d) =>
                    decimal.TryParse((s ?? "").Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out d);
                static object NumOrRawAF(string s) =>
                    TryNum(s, out var d) ? d : s;

                // Base grid odds
                foreach (var kv in m.Odds ?? Enumerable.Empty<KeyValuePair<string, string>>())
                {
                    var key = kv.Key?.Trim() ?? "";
                    var up = key.ToUpperInvariant();

                    if (up == "UNDER" || up == "OVER")
                    {
                        continue;
                    }

                  if (isAmericanFootball)
{
    // ✅ AF must NEVER expose X
    if (up == "X") continue;

    oddsOut[key] = NumOrRawAF(kv.Value);
}

                    else if (up == "GOAL" || up == "GOL")
                    {
                        oddsOut["GG"] = kv.Value;
                    }
                    else if (up == "NOGOAL" || up == "NOGOL")
                    {
                        oddsOut["NG"] = kv.Value;
                    }
                    else
                    {
                        oddsOut[key] = kv.Value;  // 1, X, 2, etc.
                    }
                }

                // --------- O/U section (Prototype-A-compatible for Basketball) ---------
                var ouOut = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in m.OUTotals ?? new Dictionary<string, Dictionary<string, string>>())
                {
                    var inner = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    if (kv.Value.TryGetValue("UNDER", out var u)) inner["U"] = u;
                    if (kv.Value.TryGetValue("OVER", out var o)) inner["O"] = o;
                    if (inner.Count > 0) ouOut[kv.Key] = inner;
                }

                if (isBasket || isTennis)
                {
                    // EXACTLY like Prototype A: only nested "O/U" for basketball
                    if (ouOut.Count > 0) oddsOut["O/U"] = ouOut;
                }
                else
                {
                    // keep existing flat UNDER/OVER for others (AF normalization included)
                    var (uBest, oBest) = PickBestOU(m.OUTotals);
                    if (uBest != null) oddsOut["UNDER"] = isAmericanFootball ? NumOrRawAF(uBest) : uBest;
                    if (oBest != null) oddsOut["OVER"] = isAmericanFootball ? NumOrRawAF(oBest) : oBest;

                    // soccer-only fallback (unchanged)
                    if (!oddsOut.ContainsKey("UNDER") && !oddsOut.ContainsKey("OVER") && isSoccer)
                    {
                        string? uFlat = null, oFlat = null;
                        m.Odds?.TryGetValue("UNDER", out uFlat);
                        if (string.IsNullOrWhiteSpace(uFlat)) m.Odds?.TryGetValue("Under", out uFlat);
                        m.Odds?.TryGetValue("OVER", out oFlat);
                        if (string.IsNullOrWhiteSpace(oFlat)) m.Odds?.TryGetValue("Over", out oFlat);
                        if (!string.IsNullOrWhiteSpace(uFlat)) oddsOut["UNDER"] = isAmericanFootball ? NumOrRawAF(uFlat) : uFlat;
                        if (!string.IsNullOrWhiteSpace(oFlat)) oddsOut["OVER"] = isAmericanFootball ? NumOrRawAF(oFlat) : oFlat;
                    }
                }
                // -----------------------------------------------------------------------

                // Handicap (1 2 + Handicap)
                var hOut = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in m.TTPlusHandicap ?? new Dictionary<string, Dictionary<string, string>>())
                {
                    var inner = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                    if (kv.Value.TryGetValue("1", out var one)) inner["1"] = isAmericanFootball ? NumOrRawAF(one) : (object)one;
                    if (kv.Value.TryGetValue("2", out var two)) inner["2"] = isAmericanFootball ? NumOrRawAF(two) : (object)two;
                    if (inner.Count > 0) hOut[kv.Key] = inner;
                }
                if (hOut.Count > 0) oddsOut["1 2 + Handicap"] = hOut;

                var sportCode = isAmericanFootball ? "americanfootball" :
                 isBaseball ? "baseball" :
                 isSoccer ? "soccer" :
                 isBasket ? "basket" :
                 isTennis ? "tennis" :
                 isRugby ? "rugby" :
                 isIceHockey ? "hockey" : "other";

                return new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
                {
                    ["sport"] = sportCode,
                    ["Teams"] = m.Teams,
                    ["Bookmaker"] = "Marathonbet",
                    ["Odds"] = oddsOut
                };
            }).ToList();

            var jsonOptions = new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            };

            // For AF & Baseball (and Hockey if you passed deferPostAndSave) we defer post/save until after enrichment.
            if (!deferPostAndSave)
            {
                // POST to endpoint
                int posted = 0, failed = 0;
                foreach (var payload in transformed)
                {
                    string teams = payload.TryGetValue("Teams", out var tObj) ? Convert.ToString(tObj) ?? "?" : "?";
                    var (ok, respBody) = await PostJsonWithRetryAsync(POST_ENDPOINT, payload);
                    if (ok) posted++; else failed++;
                    Console.WriteLine($"{(ok ? "✅" : "❌")} [Marathonbet] {teams} → {respBody}");
                    await Task.Delay(250);
                }
                Console.WriteLine($"POST summary [Marathonbet]: {posted} ok, {failed} failed.");

                // keep your JSON file export
                string jsonOutput = JsonSerializer.Serialize(transformed, jsonOptions);
                await File.WriteAllTextAsync(fileName, jsonOutput);

                Console.WriteLine($"\n Odds exported to {fileName}");
            }

            return matchesList;
        }

        // ====== O/U helpers (also reused) ======
        private static async Task<List<(string line, string under, string over)>> ParseNearestOUTotalMenuAsync(
            IPage page, ILocator anyButtonInRow)
        {
            try { await page.WaitForSelectorAsync(".dropdown-menu.show", new() { State = WaitForSelectorState.Visible, Timeout = 800 }); } catch { }

            var btnHandle = await anyButtonInRow.ElementHandleAsync();
            if (btnHandle == null) return new();

            string json = await page.EvaluateAsync<string>(@"(button) => {
                const T = s => (s||'').toString().trim();
                const vis = el => {
                    if (!el) return false;
                    const s = getComputedStyle(el), r = el.getBoundingClientRect();
                    return s.visibility !== 'hidden' && s.display !== 'none' && r.width > 0 && r.height > 0;
                };
                const center = el => { const r = el.getBoundingClientRect(); return {x:(r.left+r.right)/2, y:(r.top+r.bottom)/2}; };
                const btnC = center(button);

                const menus = Array.from(document.querySelectorAll('.dropdown-menu.show')).filter(vis);
                if (!menus.length) return '[]';
                let box = null, best = Infinity;
                for (const m of menus) {
                    const c = center(m), d2 = (c.x - btnC.x)**2 + (c.y - btnC.y)**2;
                    if (d2 < best) { best = d2; box = m; }
                }
                if (!box) return '[]';

                let lists = Array.from(box.querySelectorAll('.dropdown-content .lista-quote.colonne-3')).filter(vis);
                lists = lists.filter(l => l.querySelector('a.dropdown-item'));
                if (!lists.length) lists = Array.from(box.querySelectorAll('.lista-quote')).filter(l => vis(l) && l.querySelector('a.dropdown-item'));
                if (!lists.length) return '[]';

                let list = null, b = Infinity;
                for (const L of lists) {
                    const c = center(L), d2 = (c.x - btnC.x)**2 + (c.y - btnC.y)**2;
                    if (d2 < b) { b = d2; list = L; }
                }
                if (!list) return '[]';

                const kids = Array.from(list.children || []);
                const out = [];
                for (let i = 0; i < kids.length; i++) {
                    const k = kids[i];
                    if (!(k.matches && k.matches('a.dropdown-item'))) continue;
                    const raw = T(k.textContent);

                    let under = '', over = '', seen = 0;
                    for (let j = i + 1; j < kids.length && seen < 2; j++) {
                        const n = kids[j];
                        if (!(n.matches && n.matches('.contenitoreSingolaQuota'))) continue;
                        const lab = T(n.querySelector('.titoloQuotazione')?.textContent).toUpperCase();
                        const val = T(n.querySelector('.tipoQuotazione_1')?.textContent);
                        if (lab === 'UNDER' && !under) { under = val; seen++; }
                        else if (lab === 'OVER' && !over)  { over  = val; seen++; }
                    }
                    if (raw && (under || over)) out.push([raw, under, over]);
                }
                return JSON.stringify(out);
            }", btnHandle);

            var lines = new List<(string, string, string)>();
            try
            {
                using var doc = JsonDocument.Parse(json);
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    var raw = item[0].GetString() ?? "";
                    var under = item[1].GetString() ?? "";
                    var over = item[2].GetString() ?? "";
                    if (!string.IsNullOrWhiteSpace(raw) && (!string.IsNullOrWhiteSpace(under) || !string.IsNullOrWhiteSpace(over)))
                        lines.Add((raw, under, over));
                }
            }
            catch { }
            return lines;
        }
        private static async Task<List<(string line, string one, string two)>> ParseNearestTTMenuAsync(
                 IPage page, ILocator ttButton)
        {
            try { await page.WaitForSelectorAsync(".dropdown-menu.show", new() { State = WaitForSelectorState.Visible, Timeout = 800 }); } catch { }

            var btnHandle = await ttButton.ElementHandleAsync();
            if (btnHandle == null) return new();

            string json = await page.EvaluateAsync<string>(@"(button) => {
                const T = s => (s||'').toString().trim();
                const vis = el => {
                    if (!el) return false;
                    const s = getComputedStyle(el), r = el.getBoundingClientRect();
                    return s.visibility !== 'hidden' && s.display !== 'none' && r.width > 0 && r.height > 0;
                };
                const center = el => { const r = el.getBoundingClientRect(); return {x:(r.left+r.right)/2, y:(r.top+r.bottom)/2}; };
                const btnC = center(button);

                const menus = Array.from(document.querySelectorAll('.dropdown-menu.show')).filter(vis);
                if (!menus.length) return '[]';
                let box = null, best = Infinity;
                for (const m of menus) {
                    const c = center(m), d2 = (c.x - btnC.x)**2 + (c.y - btnC.y)**2;
                    if (d2 < best) { best = d2; box = m; }
                }
                if (!box) return '[]';

                let lists = Array.from(box.querySelectorAll('.dropdown-content .lista-quote.colonne-3')).filter(vis);
                lists = lists.filter(l => l.querySelector('a.dropdown-item'));
                if (!lists.length) lists = Array.from(box.querySelectorAll('.lista-quote.colonne-3')).filter(vis).filter(l => l.querySelector('a.dropdown-item'));
                if (!lists.length) return '[]';

                let list = null, b = Infinity;
                for (const L of lists) {
                    const c = center(L), d2 = (c.x - btnC.x)**2 + (c.y - btnC.y)**2;
                    if (d2 < b) { b = d2; list = L; }
                }
                if (!list) return '[]';

                const kids = Array.from(list.children || []);
                const out = [];
                for (let i = 0; i < kids.length; i++) {
                    const node = kids[i];
                    if (!(node.matches && node.matches('a.dropdown-item'))) continue;

                    const rawLine = T(node.textContent);

                    let one = '', two = '', seen = 0;
                    for (let j = i + 1; j < kids.length && seen < 2; j++) {
                        const n = kids[j];
                        if (!(n.matches && n.matches('.contenitoreSingolaQuota'))) continue;

                        const lab = T(n.querySelector('.titoloQuotazione')?.textContent).toUpperCase();
                        const val = T(n.querySelector('.tipoQuotazione_1')?.textContent);

                        if (lab == '1' && !one) { one = val; seen++; }
                        else if (lab == '2' && !two) { two = val; seen++; }
                    }
                    if (rawLine && (one || two)) out.push([rawLine, one, two]);
                }
                return JSON.stringify(out);
            }", btnHandle);

            var lines = new List<(string, string, string)>();
            try
            {
                using var doc = JsonDocument.Parse(json);
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    var raw = item.GetArrayLength() > 0 ? item[0].GetString() ?? "" : "";
                    var one = item.GetArrayLength() > 1 ? item[1].GetString() ?? "" : "";
                    var two = item.GetArrayLength() > 2 ? item[2].GetString() ?? "" : "";
                    if (!string.IsNullOrWhiteSpace(raw) && (!string.IsNullOrWhiteSpace(one) || !string.IsNullOrWhiteSpace(two)))
                        lines.Add((raw, one, two));
                }
            }
            catch { }
            return lines;
        }
        private static async Task<(string line, string under, string over)?> ExtractInlineOUTotalsAsync(ILocator rowContainer)
        {
            try
            {
                // Many skins show the selected O/U line here
                var lineSpan = rowContainer.Locator(".gridInterernaQuotazioni span.uo-selezionato");
                if (!await lineSpan.IsVisibleAsync(new() { Timeout = 400 })) return null;

                var rawLine = (await lineSpan.InnerTextAsync())?.Trim() ?? "";
                var line = NormalizeOUTotalLine(rawLine);
                if (string.IsNullOrWhiteSpace(line)) return null;

                // The visible UNDER / OVER cells in the same grid
                var cells = rowContainer.Locator(".gridInterernaQuotazioni .contenitoreSingolaQuota");
                int count = 0; try { count = await cells.CountAsync(); } catch { }
                if (count == 0) return null;

                string u = "", o = "";
                for (int i = 0; i < count; i++)
                {
                    try
                    {
                        var cell = cells.Nth(i);
                        var lab = ((await cell.Locator(".titoloQuotazione").InnerTextAsync()) ?? "").Trim().ToUpperInvariant();
                        var val = ((await cell.Locator(".tipoQuotazione_1").InnerTextAsync()) ?? "").Trim();
                        if (lab == "UNDER" && string.IsNullOrEmpty(u)) u = val;
                        else if (lab == "OVER" && string.IsNullOrEmpty(o)) o = val;
                    }
                    catch { }
                }

                if (string.IsNullOrWhiteSpace(u) && string.IsNullOrWhiteSpace(o)) return null;
                return (line, u, o);
            }
            catch { return null; }
        }

        private static async Task<(string line, string one, string two)?> ExtractInlineHcpNoDropdownAsync(ILocator rowContainer)
        {
            try
            {
                // Presence of the button without arrow means the selected handicap is inline
                var btnNoArrow = rowContainer.Locator(".gridInterernaQuotazioni > button.dropdown-toggle-no-arrow");
                if (!await btnNoArrow.IsVisibleAsync(new() { Timeout = 400 })) return null;

                // Line text: inside the span.uo-selezionato (e.g., "-5.5")
                var lineSpan = btnNoArrow.Locator("span.uo-selezionato");
                if (!await lineSpan.IsVisibleAsync(new() { Timeout = 400 })) return null;

                var rawLine = (await lineSpan.InnerTextAsync())?.Trim() ?? "";
                var line = NormalizeHcpLine(rawLine);
                if (string.IsNullOrWhiteSpace(line)) return null;

                // Visible 1/2 odds cells within the same grid
                var cells = rowContainer.Locator(".gridInterernaQuotazioni .contenitoreSingolaQuota");
                int count = 0; try { count = await cells.CountAsync(); } catch { }
                if (count == 0) return null;

                string one = "", two = "";
                for (int i = 0; i < count; i++)
                {
                    try
                    {
                        var cell = cells.Nth(i);
                        var lab = ((await cell.Locator(".titoloQuotazione").InnerTextAsync()) ?? "").Trim().ToUpperInvariant();
                        var val = ((await cell.Locator(".tipoQuotazione_1").InnerTextAsync()) ?? "").Trim();
                        if (lab == "1" && string.IsNullOrEmpty(one)) one = val;
                        else if (lab == "2" && string.IsNullOrEmpty(two)) two = val;
                    }
                    catch { /* keep going */ }
                }

                if (string.IsNullOrWhiteSpace(one) && string.IsNullOrWhiteSpace(two)) return null;
                return (line, one, two);
            }
            catch { return null; }
        }

        private static string BuildOUSummary(Dictionary<string, Dictionary<string, string>> ou)
        {
            if (ou == null || ou.Count == 0) return "";
            var parsed = new SortedDictionary<double, (string Under, string Over)>();
            var fallback = new SortedDictionary<string, (string Under, string Over)>(StringComparer.Ordinal);

            foreach (var (lineKey, sides) in ou)
            {
                var un = sides.TryGetValue("UNDER", out var u) ? u : null;
                var ov = sides.TryGetValue("OVER", out var v) ? v : null;

                if (double.TryParse(lineKey.Replace(',', '.'), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var lineNum))
                    parsed[lineNum] = (un, ov);
                else
                    fallback[lineKey] = (un, ov);
            }

            var parts = new List<string>();
            foreach (var kv in parsed)
                parts.Add($"{kv.Key:0.##} (UNDER: {kv.Value.Under ?? "-"}, OVER: {kv.Value.Over ?? "-"})");
            foreach (var kv in fallback)
                parts.Add($"{kv.Key} (UNDER: {kv.Value.Under ?? "-"}, OVER: {kv.Value.Over ?? "-"})");

            return string.Join(" | ", parts);
        }

        private static string NormalizeOUTotalLine(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            var t = s.Trim().Replace(",", ".").Replace('\u00A0', ' ');
            var m = Regex.Match(t, @"[+\-]?\d+(?:\.\d+)?");
            return m.Success ? m.Value : t;
        }
        private static string BuildHcpSummary(Dictionary<string, Dictionary<string, string>> hcp)
        {
            if (hcp == null || hcp.Count == 0) return "";
            var parsed = new SortedDictionary<double, (string One, string Two)>();
            var fallback = new SortedDictionary<string, (string One, string Two)>(StringComparer.Ordinal);

            foreach (var (lineKey, sides) in hcp)
            {
                var one = sides.TryGetValue("1", out var v1) ? v1 : null;
                var two = sides.TryGetValue("2", out var v2) ? v2 : null;

                if (double.TryParse(lineKey.Replace(',', '.'),
                                    NumberStyles.Float,
                                    CultureInfo.InvariantCulture,
                                    out var lineNum))
                {
                    parsed[lineNum] = (one, two);
                }
                else
                {
                    fallback[lineKey] = (one, two);
                }
            }

            var parts = new List<string>();
            foreach (var kv in parsed)
                parts.Add($"{kv.Key.ToString("0.##", CultureInfo.InvariantCulture)} (1: {kv.Value.One ?? "-"}, 2: {kv.Value.Two ?? "-"})");
            foreach (var kv in fallback)
                parts.Add($"{kv.Key} (1: {kv.Value.One ?? "-"}, 2: {kv.Value.Two ?? "-"})");

            return string.Join(" | ", parts);
        }

        private static string NormalizeHcpLine(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            var t = s.Trim().Replace(",", ".").Replace('\u00A0', ' ');
            var m = Regex.Match(t, @"[+\-]?\d+(?:\.\d+)?");
            return m.Success ? m.Value : t;
        }
        private static (string? U, string? O) PickBestOU(Dictionary<string, Dictionary<string, string>>? ou)
        {
            if (ou == null || ou.Count == 0) return (null, null);

            // try numeric sort first
            var numeric = new List<(double line, string? U, string? O)>();
            foreach (var kv in ou)
            {
                var key = (kv.Key ?? "").Replace(',', '.');
                if (double.TryParse(key, NumberStyles.Float, CultureInfo.InvariantCulture, out var num))
                {
                    kv.Value.TryGetValue("UNDER", out var u);
                    kv.Value.TryGetValue("OVER", out var o);
                    numeric.Add((num, u, o));
                }
            }

            if (numeric.Count > 0)
            {
                var best = numeric.OrderBy(x => x.line).First();
                return (best.U, best.O);
            }

            // fallback: first non-numeric entry
            foreach (var kv in ou)
            {
                kv.Value.TryGetValue("UNDER", out var u);
                kv.Value.TryGetValue("OVER", out var o);
                if (!string.IsNullOrWhiteSpace(u) || !string.IsNullOrWhiteSpace(o))
                    return (u, o);
            }

            return (null, null);
        }


    }
}
