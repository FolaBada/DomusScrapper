using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Playwright;

namespace DomusScrapper
{
    public static partial class DomusScraper
    {

        private static string CanonTeamsKey(string teams)
        {
            return (teams ?? "")
                .Trim()
                .Replace(" - ", " vs ")
                .Replace(" VS ", " vs ")
                .Replace(" Vs ", " vs ")
                .Replace("  ", " ")
                .ToUpperInvariant();
        }


        private static async Task<(string TeamsKey, string TeamsString, List<(string Label, string Odd)> Odds)?> ProcessGiocatoriBasketRowAsync(
            IPage page,
            ILocator row,
            string marketName,
            string marketSlug,
            int rowIndex,
            int totalRows)
        {
            // teams before expand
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

            Console.WriteLine($"[GiocatoriBasket/{marketSlug}][Row {rowIndex}/{totalRows}] Market: {marketName}");
            Console.WriteLine($"[GiocatoriBasket/{marketSlug}][Row {rowIndex}/{totalRows}] Expanding fixture: {home} vs {away}");

            var expander = row.Locator("p[title]").First;
            await expander.ClickAsync(new() { Force = true, NoWaitAfter = true });
            await page.WaitForTimeoutAsync(300);

            // expanded panel
            var panel = page.Locator("div.tabella-quote-extra.show").First;
            if (!await panel.IsVisibleAsync(new() { Timeout = 1500 }))
            {
                Console.WriteLine($"[GiocatoriBasket/{marketSlug}] No open panel for: {home} vs {away}");
                return null;
            }

            var panelHandle = await panel.ElementHandleAsync();
            if (panelHandle == null) return null;

            var container = await FindScrollableAncestorAsync(panelHandle);

            // Basketball: collect OVER/UNDER (not just SI)
            var odds = await ScrollAndCollectBasketOddsAsync(page, container, marketSlug, home, away);

            // collapse
            await expander.ClickAsync(new() { Force = true, NoWaitAfter = true });
            await page.WaitForTimeoutAsync(150);

            var teamsString = $"{home} vs {away}";
            var teamsKey = CanonTeamsKey(teamsString);
            return (teamsKey, teamsString, odds);

        }

        private static async Task<List<(string Label, string Odd)>> ScrollAndCollectBasketOddsAsync(
            IPage page,
            IElementHandle containerEl,
            string marketSlug,
            string home,
            string away)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var results = new List<(string Label, string Odd)>();

            await containerEl.EvaluateAsync("el => el.scrollIntoView({behavior:'instant', block:'center'})");
            await page.WaitForTimeoutAsync(150);

            var box = await containerEl.BoundingBoxAsync();
            if (box != null)
            {
                await page.Mouse.MoveAsync(box.X + box.Width / 2, box.Y + Math.Min(40, box.Height / 2));
                await page.WaitForTimeoutAsync(80);
            }

            try { await containerEl.EvaluateAsync("el => el.scrollTop = 0"); } catch { }
            await page.WaitForTimeoutAsync(150);

            int stagnant = 0;
            int lastTop = -1;

            while (stagnant < 10)
            {
                // Your example: <div class="quota quota-con-nome"><span>OVER (...)</span><span>1.48</span></div>
                var rowHandles = await containerEl.QuerySelectorAllAsync("div.quota.quota-con-nome");
                foreach (var rh in rowHandles)
                {
                    try
                    {
                        var spans = await rh.QuerySelectorAllAsync("span");
                        if (spans.Count < 2) continue;

                        var label = (await spans[0].InnerTextAsync()).Trim();
                        var odd = (await spans[1].InnerTextAsync()).Trim();

                        // Only keep OVER/UNDER style lines
                        // Keep OVER/UNDER lines, but also allow YES/NO style props (common for Doppia Doppia etc.)
                        var upper = label.ToUpperInvariant();

                        // ✅ keep only OVER (ignore UNDER entirely)
                        var isOver = upper.Contains("OVER");

                        // ✅ keep SI/NO for markets like Doppia Doppia
                        var isYesNo = upper.StartsWith("SI") || upper.StartsWith("NO");

                        if (!isOver && !isYesNo)
                            continue;




                        var key = label + "|" + odd;
                        if (seen.Add(key))
                        {
                            results.Add((label, odd));
                            Console.WriteLine($"[GiocatoriBasket/{marketSlug}][{home} vs {away}] {label} => {odd}");
                        }
                    }
                    catch { }
                }

                int top = 0, ch = 0, sh = 0;
                try
                {
                    top = await containerEl.EvaluateAsync<int>("el => el.scrollTop");
                    ch = await containerEl.EvaluateAsync<int>("el => el.clientHeight");
                    sh = await containerEl.EvaluateAsync<int>("el => el.scrollHeight");
                }
                catch { break; }

                if (top >= sh - ch - 2) break;

                await page.Mouse.WheelAsync(0, 1400);
                await page.WaitForTimeoutAsync(180);

                int newTop = await containerEl.EvaluateAsync<int>("el => el.scrollTop");
                stagnant = (newTop == lastTop) ? stagnant + 1 : 0;
                lastTop = newTop;
            }

            // optional scroll back up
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

        private static async Task<Dictionary<string, Dictionary<string, Dictionary<string, Dictionary<string, string>>>>>
          CollectGiocatoriBasketByMatchAsync(IPage page)

        {
            // TeamsKey -> MarketSlug -> (Label -> Odd)
            // TeamsKey -> MarketSlug -> TeamsString -> (Label -> Odd)
            var byMatch = new Dictionary<string, Dictionary<string, Dictionary<string, Dictionary<string, string>>>>(StringComparer.OrdinalIgnoreCase);

            await page.WaitForTimeoutAsync(250);

            var giocatori = page.Locator("div.elemento-macro:has-text('Giocatori')").First;

            if (!await giocatori.IsVisibleAsync(new() { Timeout = 2000 }))
            {
                Console.WriteLine("[GiocatoriBasket] 'Giocatori' macro NOT visible. Skipping basket giocatori.");
                return byMatch;
            }

            Console.WriteLine("[GiocatoriBasket] Clicking 'Giocatori' macro...");
            await giocatori.ScrollIntoViewIfNeededAsync();
            await giocatori.ClickAsync(new() { Force = true });
            await page.WaitForTimeoutAsync(400);

            var markets = new[]
            {
        new { Name = "Doppia Doppia",            Id = "a-2086", Slug = "doppia_doppia" },
        new { Name = "Punti + Assist",           Id = "a-2694", Slug = "punti_assist" },
        new { Name = "Punti + Rimbalzi",         Id = "a-2695", Slug = "punti_rimbalzi" },
        // new { Name = "Stoppate+Rubate",          Id = "a-3118", Slug = "stoppate_rubate" },
        // new { Name = "U/O Punti + T/T",          Id = "a-2920", Slug = "uo_punti_tt" },
        // new { Name = "U/O Assist + T/T",         Id = "a-2921", Slug = "uo_assist_tt" },
        new { Name = "U/O Rimbalzi + T/T",       Id = "a-2922", Slug = "uo_rimbalzi_tt" },
        // new { Name = "U/O Tiri da Tre + T/T",    Id = "a-3115", Slug = "uo_tiri_da_tre_tt" },
        // new { Name = "T/T + Doppia Doppia",      Id = "a-3122", Slug = "tt_doppia_doppia" },
        new { Name = "Punti",                    Id = "a-2233", Slug = "punti" },
        // new { Name = "Rimbalzi",                 Id = "a-2235", Slug = "rimbalzi" },
        // new { Name = "Assist",                   Id = "a-2234", Slug = "assist" },
        // new { Name = "Tiri da Tre",              Id = "a-2088", Slug = "tiri_da_tre" },
        // new { Name = "Stoppate",                 Id = "a-2092", Slug = "stoppate" },
    };

            foreach (var m in markets)
            {
                var market = page.Locator($"div.filter.Zprincipali[data-id='{m.Id}']").First;
                if (!await market.IsVisibleAsync(new() { Timeout = 1200 }))
                {
                    Console.WriteLine($"[GiocatoriBasket] Market not visible, skipping: {m.Name} ({m.Id})");
                    continue;
                }

                await market.ScrollIntoViewIfNeededAsync();
                await market.ClickAsync(new() { Force = true });
                await page.WaitForTimeoutAsync(700);

                var rows = page.Locator("div.tabellaQuoteSquadre.pointer.notActive");
                var rowCount = await rows.CountAsync();

                Console.WriteLine($"[GiocatoriBasket/{m.Slug}] rows locator count: {rowCount}");
                if (rowCount == 0)
                    continue;

                int limit = Math.Min(rowCount, 10);

                for (int i = 0; i < limit; i++)
                {
                    var row = rows.Nth(i);

                    // ✅ Use your existing method; it must return (teamsKey, oddsList)
                    var result = await ProcessGiocatoriBasketRowAsync(page, row, m.Name, m.Slug, i + 1, limit);

                    if (result == null) continue;

                    var (teamsKey, teamsString, oddsList) = result.Value;

                    if (!byMatch.TryGetValue(teamsKey, out var marketsDict))
                    {
                        marketsDict = new Dictionary<string, Dictionary<string, Dictionary<string, string>>>(StringComparer.OrdinalIgnoreCase);
                        byMatch[teamsKey] = marketsDict;
                    }

                    if (!marketsDict.TryGetValue(m.Slug, out var teamsDict))
                    {
                        teamsDict = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
                        marketsDict[m.Slug] = teamsDict;
                    }

                    // ✅ Use teamsString FROM result.Value (do NOT redeclare it, do NOT use home/away here)
                    if (!teamsDict.TryGetValue(teamsString, out var labelDict))
                    {
                        labelDict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        teamsDict[teamsString] = labelDict;
                    }

                    foreach (var (label, odd) in oddsList)
                        labelDict[label] = odd;

                    foreach (var (label, odd) in oddsList)
                        labelDict[label] = odd;

                }
            }

            return byMatch;
        }


    }
}
