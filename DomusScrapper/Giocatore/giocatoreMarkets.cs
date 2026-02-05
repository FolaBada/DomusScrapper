using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Playwright;

namespace DomusScrapper
{
    public static partial class DomusScraper
    {
        private static async Task RunGiocatoriMarketsAndSaveAsync(
    IPage page,
    string sport,
    string league)
        {
            await page.WaitForTimeoutAsync(250);

            var giocatori = page.Locator("div.elemento-macro[data-id='m-266']").First;
            if (!await giocatori.IsVisibleAsync(new() { Timeout = 1200 }))
                return;

            await giocatori.ClickAsync();
            await page.WaitForTimeoutAsync(200);

            var markets = new[]
          {

    new { Name = "Autogoal Giocatore",   Id = "a-2808", Slug = "autogoal" },
    // new { Name = "Cartellino",           Id = "a-2526", Slug = "cartellino" },

//     new { Name = "Cartellino XXL",       Id = "a-2852", Slug = "cartellino_xxl" },
//     new { Name = "Palo Giocatore",       Id = "a-2807", Slug = "palo_giocatore" },
//     new { Name = "Entra e Segna",        Id = "a-2688", Slug = "entra_e_segna" },
//     new { Name = "Primo Ammonito",       Id = "a-2528", Slug = "primo_ammonito" },
//     new { Name = "Ammonito Tempo X",     Id = "a-2724", Slug = "ammonito_tempo_x" },
//     new { Name = "Espulso",              Id = "a-2527", Slug = "espulso" },

//     new { Name = "Assist",               Id = "a-2287", Slug = "assist" },
//     new { Name = "Assist DUO",           Id = "a-2858", Slug = "assist_duo" },
//     new { Name = "Assist Tempo X",       Id = "a-2691", Slug = "assist_tempo_x" },

//     new { Name = "Goal+Assist+Giallo",   Id = "a-2708", Slug = "goal_assist_giallo" },
//     new { Name = "Goal Assist o Giallo", Id = "a-2709", Slug = "goal_assist_o_giallo" },
//     new { Name = "Goal+Giallo",          Id = "a-2690", Slug = "goal_giallo" },
//     new { Name = "Allenatore Ammonito",  Id = "a-2193", Slug = "allenatore_ammonito" },
// new { Name = "Allenatore Espulso",   Id = "a-2276", Slug = "allenatore_espulso" },
};


            foreach (var m in markets)
            {
                var market = page.Locator($"div.filter.Zprincipali[data-id='{m.Id}']").First;
                if (!await market.IsVisibleAsync(new() { Timeout = 1200 }))
                {
                    Console.WriteLine($"[Giocatori] Market not visible, skipping: {m.Name} ({m.Id})");
                    continue;
                }

                await market.ScrollIntoViewIfNeededAsync();
                await market.ClickAsync(new() { Force = true });
                await page.WaitForTimeoutAsync(700);

                Console.WriteLine();
                Console.WriteLine($"==================== MARKET START: {m.Slug} ====================");


                Console.WriteLine($"[Giocatori] >>> Market selected: {m.Name} ({m.Id})");


                var rows = page.Locator("div.tabellaQuoteSquadre.pointer.notActive");
                await rows.First.WaitForAsync(new() { State = WaitForSelectorState.Visible, Timeout = 20000 });

                var collected = new List<object>();

                int limit = Math.Min(await rows.CountAsync(), 10);
                Console.WriteLine($"[Giocatori/{m.Slug}] Rows detected: {limit}");

                for (int i = 0; i < limit; i++)
                {
                    var row = rows.Nth(i);

                    // pass market context down so logs show market + teams
                    var result = await ProcessGiocatoriRowAsync(page, row, m.Name, m.Slug, i + 1, limit);

                    if (result != null)
                        collected.Add(result);

                    Console.WriteLine("------------------------------------------------------------");
                }



                SaveGiocatoriFile(sport, league, m.Slug, collected);
                Console.WriteLine($"==================== MARKET END: {m.Slug} ======================");
                Console.WriteLine();

            }
        }




        private sealed class GiocatoriRowResult
        {
            public string Home { get; set; } = "";
            public string Away { get; set; } = "";
            public string Market { get; set; } = "";
            public List<(string Label, string Odd)> Odds { get; set; } = new();
        }


private static async Task<bool> ClickSoccerTeamsAsync(IPage page, ILocator matchRow)
{
    try
    {
        var link = matchRow.Locator("a").First;

        if (!await link.IsVisibleAsync())
            return false;

        await link.ScrollIntoViewIfNeededAsync();
        await link.ClickAsync(new() { Timeout = 3000 });

        // wait for match page to load (Giocatori macro exists only here)
        await page.WaitForSelectorAsync(
            "div.elemento-macro[data-id='m-244']",
            new() { Timeout = 10000 }
        );

        return true;
    }
    catch
    {
        return false;
    }
}
private static async Task<bool> ClickMatchGiocatoriAsync(IPage page)
{
    try
    {
        var btn = page.Locator("div.elemento-macro[data-id='m-244']").First;

        if (!await btn.IsVisibleAsync(new() { Timeout = 2000 }))
            return false;

        var cls = await btn.GetAttributeAsync("class") ?? "";
        if (cls.Contains("icona-selezionata"))
            return true;

        await btn.ScrollIntoViewIfNeededAsync();
        await btn.ClickAsync(new() { Timeout = 2000 });
        await page.WaitForTimeoutAsync(300);

        cls = await btn.GetAttributeAsync("class") ?? "";
        return cls.Contains("icona-selezionata");
    }
    catch
    {
        return false;
    }
}
private static async Task<bool> ClickFirstSoccerMatchAsync(IPage page)
{
    try
    {
        Console.WriteLine("🧪 [TEST] Trying to click first soccer match…");

        // DO NOT filter by notActive
        var link = page
            .Locator(".tabellaQuoteSquadre a[href]")
            .First;

        if (!await link.IsVisibleAsync(new() { Timeout = 3000 }))
        {
            Console.WriteLine("❌ [TEST] Match link not visible");
            return false;
        }

        await link.ScrollIntoViewIfNeededAsync();
        await link.ClickAsync(new() { Timeout = 3000 });

        Console.WriteLine("✅ [TEST] Match clicked");
        return true;
    }
    catch (Exception ex)
    {
        Console.WriteLine("❌ [TEST] ClickFirstSoccerMatchAsync failed: " + ex.Message);
        return false;
    }
}


private static async Task<bool> OpenSoccerMatchAsync(IPage page, ILocator matchRow)
{
    try
    {
        var link = matchRow.Locator("a[href*='/scommesse-sportive/calcio/']").First;

        if (!await link.IsVisibleAsync())
            return false;

        await link.ScrollIntoViewIfNeededAsync();
        await link.ClickAsync(new() { Timeout = 3000 });

        // wait for match page macros
        await page.WaitForSelectorAsync(
            "div.elemento-macro[data-id='m-244']",
            new() { Timeout = 10000 }
        );

        return true;
    }
    catch
    {
        return false;
    }
}


private static async Task<bool> EnsureMatchGiocatoriAsync(IPage page)
{
    try
    {
        var btn = page.Locator("div.elemento-macro[data-id='m-244']").First;

        if (!await btn.IsVisibleAsync(new() { Timeout = 2000 }))
            return false;

        var cls = await btn.GetAttributeAsync("class") ?? "";
        if (cls.Contains("icona-selezionata"))
            return true;

        await btn.ScrollIntoViewIfNeededAsync();
        await btn.ClickAsync(new() { Timeout = 2000 });
        await page.WaitForTimeoutAsync(400);

        cls = await btn.GetAttributeAsync("class") ?? "";
        return cls.Contains("icona-selezionata");
    }
    catch
    {
        return false;
    }
}



        private static async Task<List<(string Label, string Odd)>> ScrollAndCollectSiAsync(
            IPage page,
            IElementHandle containerEl,
            string marketSlug,
            string home,
            string away)


        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var results = new List<(string Label, string Odd)>();

            // bring into view
            await containerEl.EvaluateAsync("el => el.scrollIntoView({behavior:'instant', block:'center'})");
            await page.WaitForTimeoutAsync(150);

            // hover/mouse move so wheel affects this container
            var box = await containerEl.BoundingBoxAsync();
            if (box != null)
            {
                await page.Mouse.MoveAsync(box.X + box.Width / 2, box.Y + Math.Min(40, box.Height / 2));
                await page.WaitForTimeoutAsync(80);
            }

            // start at top
            try { await containerEl.EvaluateAsync("el => el.scrollTop = 0"); } catch { }
            await page.WaitForTimeoutAsync(150);

            int stagnant = 0;
            int lastTop = -1;

            while (stagnant < 10)
            {
                // grab visible odds rows
                var rowHandles = await containerEl.QuerySelectorAllAsync("div.quota.quota-con-nome");
                foreach (var rh in rowHandles)
                {
                    try
                    {
                        var spans = await rh.QuerySelectorAllAsync("span");
                        if (spans.Count < 2) continue;

                        var label = (await spans[0].InnerTextAsync()).Trim();
                        var odd = (await spans[1].InnerTextAsync()).Trim();

                        // same behavior as your Autogoal flow: only "SI"
                        if (!label.StartsWith("SI", StringComparison.OrdinalIgnoreCase))
                            continue;

                        var key = label + "|" + odd;
                        if (seen.Add(key))
                        {
                            results.Add((label, odd));
                            Console.WriteLine($"[Giocatori/{marketSlug}][{home} vs {away}] {label} => {odd}");
                        }
                    }
                    catch { }
                }

                // check scroll position
                int top = 0, ch = 0, sh = 0;
                try
                {
                    top = await containerEl.EvaluateAsync<int>("el => el.scrollTop");
                    ch = await containerEl.EvaluateAsync<int>("el => el.clientHeight");
                    sh = await containerEl.EvaluateAsync<int>("el => el.scrollHeight");
                }
                catch { break; }

                if (top >= sh - ch - 2) break;

                // scroll down via wheel (visible, triggers events)
                await page.Mouse.WheelAsync(0, 1400);
                await page.WaitForTimeoutAsync(180);

                int newTop = await containerEl.EvaluateAsync<int>("el => el.scrollTop");
                stagnant = (newTop == lastTop) ? stagnant + 1 : 0;
                lastTop = newTop;
            }

            // scroll back up (optional)
            for (int i = 0; i < 25; i++)
            {
                int top = await containerEl.EvaluateAsync<int>("el => el.scrollTop");
                if (top <= 0) break;

                await page.Mouse.WheelAsync(0, -1600);
                await page.WaitForTimeoutAsync(140);
            }

            try { await containerEl.EvaluateAsync("el => el.scrollTop = 0"); } catch { }
            await page.WaitForTimeoutAsync(120);

            return results;
        }


        private static async Task<GiocatoriRowResult?> ProcessGiocatoriRowAsync(
            IPage page,
            ILocator row,
            string marketName,
            string marketSlug,
            int rowIndex,
            int totalRows)
        {
            // ✅ Read teams BEFORE expanding
            string home = "UNKNOWN_HOME";
            string away = "UNKNOWN_AWAY";

            try
            {
                var teams = row.Locator("p[title]");
                if (await teams.CountAsync() >= 2)
                {
                    home = ((await teams.Nth(0).GetAttributeAsync("title")) ?? (await teams.Nth(0).InnerTextAsync())).Trim();
                    away = ((await teams.Nth(1).GetAttributeAsync("title")) ?? (await teams.Nth(1).InnerTextAsync())).Trim();
                }
            }
            catch { }

            // ✅ Log market + teams BEFORE click
            Console.WriteLine($"[Giocatori/{marketSlug}][Row {rowIndex}/{totalRows}] Market: {marketName}");
            Console.WriteLine($"[Giocatori/{marketSlug}][Row {rowIndex}/{totalRows}] Expanding fixture: {home} vs {away}");

            // ✅ Expand
            var expander = row.Locator("p[title]").First;
            await expander.ClickAsync(new() { Force = true, NoWaitAfter = true });
            await page.WaitForTimeoutAsync(300);

            // ✅ Panel
            var panel = page.Locator("div.tabella-quote-extra.show").First;
            if (!await panel.IsVisibleAsync(new() { Timeout = 1500 }))
            {
                Console.WriteLine($"[Giocatori/{marketSlug}] No open panel for: {home} vs {away}");
                return null;
            }

            var panelHandle = await panel.ElementHandleAsync();
            if (panelHandle == null) return null;

            var container = await FindScrollableAncestorAsync(panelHandle);

            // ✅ SI-only for ALL markets (as you stated)
            var odds = await ScrollAndCollectSiAsync(page, container, marketSlug, home, away);

            // ✅ Collapse
            await expander.ClickAsync(new() { Force = true, NoWaitAfter = true });
            await page.WaitForTimeoutAsync(150);

            return new GiocatoriRowResult
            {
                Home = home,
                Away = away,
                Market = marketSlug,
                Odds = odds
            };
        }


        private static bool TryParseSoccerSiLabel(string label, out string team, out string player)
        {
            team = "";
            player = "";

            label = (label ?? "").Trim();

            // Expected: "SI (PLAYER (TEAM))"
            var m = System.Text.RegularExpressions.Regex.Match(
                label,
                @"^SI\s*\((.+?)\s*\((.+?)\)\)\s*$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase
            );

            if (m.Success)
            {
                player = m.Groups[1].Value.Trim();
                team = m.Groups[2].Value.Trim();
                return !string.IsNullOrWhiteSpace(player) && !string.IsNullOrWhiteSpace(team);
            }

            // Fallback: "SI (PLAYER)"  (team missing)
            m = System.Text.RegularExpressions.Regex.Match(
                label,
                @"^SI\s*\((.+?)\)\s*$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase
            );

            if (m.Success)
            {
                player = m.Groups[1].Value.Trim();
                team = "";
                return !string.IsNullOrWhiteSpace(player);
            }

            return false;
        }


        private static async Task<
            Dictionary<string, Dictionary<string, Dictionary<string, Dictionary<string, Dictionary<string, string>>>>>
        > CollectGiocatoriCalcioByMatchAsync(IPage page)
        {
            await page.WaitForTimeoutAsync(250);

            // TeamsKey -> MarketSlug -> Team -> Player -> {SI/NO -> odd}
            var outByMatch =
                new Dictionary<string, Dictionary<string, Dictionary<string, Dictionary<string, Dictionary<string, string>>>>>(StringComparer.OrdinalIgnoreCase);

            var giocatori = page.Locator("div.elemento-macro[data-id='m-266']").First;
            if (!await giocatori.IsVisibleAsync(new() { Timeout = 1200 }))
                return outByMatch;

            await giocatori.ClickAsync();
            await page.WaitForTimeoutAsync(200);

            var markets = new[]
            {
        new { Name = "Autogoal Giocatore",   Id = "a-2808", Slug = "autogoal" },
        new { Name = "Cartellino",           Id = "a-2526", Slug = "cartellino" },
        // new { Name = "Cartellino XXL",       Id = "a-2852", Slug = "cartellino_xxl" },
        new { Name = "Palo Giocatore",       Id = "a-2807", Slug = "palo_giocatore" },
        new { Name = "Entra e Segna",        Id = "a-2688", Slug = "entra_e_segna" },
        new { Name = "Primo Ammonito",       Id = "a-2528", Slug = "primo_ammonito" },
        new { Name = "Ammonito Tempo X",     Id = "a-2724", Slug = "ammonito_tempo_x" },
        new { Name = "Espulso",              Id = "a-2527", Slug = "espulso" },
        new { Name = "Assist",               Id = "a-2287", Slug = "assist" },
        new { Name = "Assist DUO",           Id = "a-2858", Slug = "assist_duo" },
        new { Name = "Assist Tempo X",       Id = "a-2691", Slug = "assist_tempo_x" },
        new { Name = "Goal+Assist+Giallo",   Id = "a-2708", Slug = "goal_assist_giallo" },
        new { Name = "Goal Assist o Giallo", Id = "a-2709", Slug = "goal_assist_o_giallo" },
        new { Name = "Goal+Giallo",          Id = "a-2690", Slug = "goal_giallo" },
        new { Name = "Allenatore Ammonito",  Id = "a-2193", Slug = "allenatore_ammonito" },
        new { Name = "Allenatore Espulso",   Id = "a-2276", Slug = "allenatore_espulso" },
    };

            foreach (var m in markets)
            {
                var market = page.Locator($"div.filter.Zprincipali[data-id='{m.Id}']").First;
                if (!await market.IsVisibleAsync(new() { Timeout = 1200 }))
                {
                    Console.WriteLine($"[Giocatori] Market not visible, skipping: {m.Name} ({m.Id})");
                    continue;
                }

                await market.ScrollIntoViewIfNeededAsync();
                await market.ClickAsync(new() { Force = true });
                await page.WaitForTimeoutAsync(700);

                Console.WriteLine($"==================== MARKET START: {m.Slug} ====================");

                var rows = page.Locator("div.tabellaQuoteSquadre.pointer.notActive");
                await rows.First.WaitForAsync(new() { State = WaitForSelectorState.Visible, Timeout = 20000 });

                int limit = Math.Min(await rows.CountAsync(), 10);

                for (int i = 0; i < limit; i++)
                {
                    var row = rows.Nth(i);

                    var rr = await ProcessGiocatoriRowAsync(page, row, m.Name, m.Slug, i + 1, limit);
                    if (rr == null) continue;

                    var teamsKey = CanonTeamsKey($"{rr.Home} vs {rr.Away}");

                    if (!outByMatch.TryGetValue(teamsKey, out var marketMap))
                    {
                        marketMap = new Dictionary<string, Dictionary<string, Dictionary<string, Dictionary<string, string>>>>(StringComparer.OrdinalIgnoreCase);
                        outByMatch[teamsKey] = marketMap;
                    }

                    if (!marketMap.TryGetValue(m.Slug, out var teamMap))
                    {
                        teamMap = new Dictionary<string, Dictionary<string, Dictionary<string, string>>>(StringComparer.OrdinalIgnoreCase);
                        marketMap[m.Slug] = teamMap;
                    }

                    foreach (var (label, oddStr) in rr.Odds)
                    {
                        if (!TryParseSoccerSiLabel(label, out var team, out var player))
                            continue;

                        if (string.IsNullOrWhiteSpace(team))
                            team = rr.Home; // fallback if team missing

                        if (!teamMap.TryGetValue(team, out var playerMap))
                        {
                            playerMap = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
                            teamMap[team] = playerMap;
                        }

                        if (!playerMap.TryGetValue(player, out var siNoMap))
                        {
                            siNoMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                            playerMap[player] = siNoMap;
                        }

                        siNoMap["SI"] = oddStr;
                        if (!siNoMap.ContainsKey("NO")) siNoMap["NO"] = "";
                    }
                }

                Console.WriteLine($"==================== MARKET END: {m.Slug} ======================");
            }

            return outByMatch;
        }



        private static void SaveGiocatoriFile(
            string sport,
            string league,
            string market,
            List<object> data)
        {
            var baseDir = AppContext.BaseDirectory;

            // THIS is where the folder is created
            var giocatoriDir = Path.Combine(baseDir, "giocatori");
            Directory.CreateDirectory(giocatoriDir);

            var file =
                $"{MakeSafeFilePart(sport)}_" +
        $"{MakeSafeFilePart(league).Replace(" ", "_")}_" +
                $"{market}.json";

            var path = Path.Combine(giocatoriDir, file);

            File.WriteAllText(
                path,
                JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true })
            );

            Console.WriteLine($"[Giocatori] Saved → {path}");
        }

    }
}
