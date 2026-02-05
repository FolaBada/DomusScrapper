using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Playwright;

namespace DomusScrapper
{
    public static partial class DomusScraper
    {
        private static async Task EnrichBaseballOUAsync(IPage page, List<MatchData> matches)
        {
            if (matches == null || matches.Count == 0) return;

            // Open the global Under/Over filter if present
            try
            {
                await OpenOUFilterFromFirstFixtureAsync(page);
                var opened = await ClickVisibleOUFilterAsync(page);
                if (!opened)
                {
                    Console.WriteLine("[BB/O-U] Under/Over filter not found — skipping.");
                    return;
                }
            }
            catch
            {
                Console.WriteLine("[BB/O-U] Error opening O/U macro — skipping.");
                return;
            }

            await HandleRandomPopup(page);
            await page.WaitForTimeoutAsync(150);

            var byTeams = new Dictionary<string, MatchData>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in matches)
            {
                var k = (m?.Teams ?? "").Replace('\u00A0', ' ').Trim();
                if (!string.IsNullOrWhiteSpace(k) && !byTeams.ContainsKey(k)) byTeams[k] = m;
                m.OUTotals ??= new(StringComparer.OrdinalIgnoreCase);
            }

            var rows = page.Locator(".tabellaQuoteSquadre");
            int rowCount = 0; try { rowCount = await rows.CountAsync(); } catch { }
            if (rowCount == 0) return;

            for (int i = 0; i < rowCount; i++)
            {
                var row = rows.Nth(i);

                // teams key
                string keyTeams = "";
                try
                {
                    var names = await row.Locator("p.font-weight-bold").AllInnerTextsAsync();
                    var list = names.Select(t => Regex.Replace((t ?? "").Replace('\u00A0', ' ').Trim(), @"\s+", " "))
                                    .Where(t => !string.Equals(t, "vs", StringComparison.OrdinalIgnoreCase))
                                    .Take(2).ToList();
                    if (list.Count == 2) keyTeams = $"{list[0]} vs {list[1]}";
                }
                catch { }

                if (string.IsNullOrWhiteSpace(keyTeams) || !byTeams.TryGetValue(keyTeams, out var match)) continue;

                var rowContainer = row.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First;
                try { await rowContainer.ScrollIntoViewIfNeededAsync(); } catch { }
                await page.WaitForTimeoutAsync(80);

                // Try dropdown first (collect all lines near this button)
                var dropdownBtn = rowContainer.Locator(".gridInterernaQuotazioni button.dropdown-toggle:not(.dropdown-toggle-no-arrow)")
                                              .Filter(new() { Has = rowContainer.Locator("span.uo-selezionato") })
                                              .First;
                bool got = false;
                try
                {
                    if (await dropdownBtn.IsVisibleAsync(new() { Timeout = 500 }))
                    {
                        var opened = await OpenDropdownNearAsync(page, dropdownBtn);
                        if (opened)
                        {
                            var tuples = await ParseNearestOUTotalMenuAsync(page, dropdownBtn); // (raw, UNDER, OVER)
                            if (tuples != null && tuples.Count > 0)
                            {
                                foreach (var (raw, under, over) in tuples)
                                {
                                    var line = NormalizeOUTotalLine(raw);
                                    if (string.IsNullOrWhiteSpace(line)) continue;

                                    var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                                    if (!string.IsNullOrWhiteSpace(under)) sides["UNDER"] = under.Trim();
                                    if (!string.IsNullOrWhiteSpace(over)) sides["OVER"] = over.Trim();

                                    if (sides.Count > 0) match.OUTotals[line] = sides;
                                }
                                got = true;
                            }
                        }
                    }
                }
                catch { }
                finally
                {
                    try { await dropdownBtn.ClickAsync(new() { Timeout = 300, Force = true }); } catch { }
                }

                // Inline fallback (no dropdown menu)
                if (!got)
                {
                    try
                    {
                        var inline = await ExtractInlineOUTotalsAsync(rowContainer);
                        if (inline is { } gotInline)
                        {
                            var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                            if (!string.IsNullOrWhiteSpace(gotInline.under)) sides["UNDER"] = gotInline.under;
                            if (!string.IsNullOrWhiteSpace(gotInline.over)) sides["OVER"] = gotInline.over;

                            if (sides.Count > 0)
                                match.OUTotals[NormalizeOUTotalLine(gotInline.line)] = sides;
                        }
                    }
                    catch { }
                }
            }

            Console.WriteLine("[BB/O-U] Enrichment done.");
        }

   private static async Task EnrichBaseballHandicapAsync(IPage page, List<MatchData> matches)
        {
            if (matches == null || matches.Count == 0) return;

            // 1) Click the "Handicap" filter for Baseball (data-id='a-432'), fallback to text
            bool clickedFilter = false;
            try
            {
                var tile = page.Locator("div.filter.Zprincipali[data-id='a-432'] >> text=Handicap");
                if (await tile.IsVisibleAsync(new() { Timeout = 800 }))
                {
                    await tile.ClickAsync();
                    clickedFilter = true;
                }
            }
            catch { }

            if (!clickedFilter)
            {
                try
                {
                    var alt = page.GetByText("Handicap")
                                  .Locator("xpath=ancestor::div[contains(@class,'filter') and contains(@class,'Zprincipali')]");
                    if (await alt.IsVisibleAsync(new() { Timeout = 800 }))
                    {
                        await alt.ClickAsync();
                        clickedFilter = true;
                    }
                }
                catch { }
            }

            if (!clickedFilter)
            {
                Console.WriteLine("[BB/Handicap] Handicap filter not found — skipping.");
                return;
            }

            await page.WaitForTimeoutAsync(250);

            // 2) Index by Teams
            var byTeams = new Dictionary<string, MatchData>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in matches)
            {
                var k = (m?.Teams ?? "").Replace('\u00A0', ' ').Trim();
                if (!string.IsNullOrWhiteSpace(k) && !byTeams.ContainsKey(k))
                    byTeams[k] = m;
                m.TTPlusHandicap ??= new(StringComparer.OrdinalIgnoreCase);
            }

            // 3) Iterate rows → capture inline + dropdown handicap
            var rows = page.Locator(".tabellaQuoteSquadre");
            int rowCount = 0; try { rowCount = await rows.CountAsync(); } catch { }
            if (rowCount == 0) return;

            int rowsUpdated = 0;

            for (int i = 0; i < rowCount; i++)
            {
                var row = rows.Nth(i);

                // Row → team key
                string keyTeams = "";
                try
                {
                    var names = await row.Locator("p.font-weight-bold").AllInnerTextsAsync();
                    var list = names.Select(t => Regex.Replace((t ?? "").Replace('\u00A0', ' ').Trim(), @"\s+", " "))
                                    .Where(t => !string.Equals(t, "vs", StringComparison.OrdinalIgnoreCase))
                                    .Take(2)
                                    .ToList();
                    if (list.Count == 2) keyTeams = $"{list[0]} vs {list[1]}";
                }
                catch { }

                if (string.IsNullOrWhiteSpace(keyTeams) || !byTeams.TryGetValue(keyTeams, out var match))
                    continue;

                var rowContainer = row.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First;

                // Keep in view for stability
                await KeepInViewAsync(page, rowContainer);

                // A) Inline selected handicap (no-dropdown arrow)
                try
                {
                    var inline = await ExtractInlineHcpNoDropdownAsync(rowContainer);
                    if (inline is { } found)
                    {
                        var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        if (!string.IsNullOrWhiteSpace(found.one)) sides["1"] = found.one;
                        if (!string.IsNullOrWhiteSpace(found.two)) sides["2"] = found.two;

                        if (sides.Count > 0)
                            match.TTPlusHandicap[found.line] = sides;
                    }
                }
                catch { /* non-fatal */ }

                // B) Dropdown handicap → parse all lines (1/2)
                var buttons = rowContainer.Locator("button.dropdown-toggle");
                int btnCount = 0; try { btnCount = await buttons.CountAsync(); } catch { }
                if (btnCount == 0) continue;

                for (int b = 0; b < btnCount; b++)
                {
                    var btn = buttons.Nth(b);
                    try
                    {
                        if (!await btn.IsVisibleAsync(new() { Timeout = 600 })) continue;

                        await KeepInViewAsync(page, btn);
                        await btn.ClickAsync(new() { Timeout = 1500 });

                        try
                        {
                            await page.WaitForSelectorAsync(".dropdown-menu.show", new() { State = WaitForSelectorState.Visible, Timeout = 1200 });
                            await page.WaitForTimeoutAsync(120);
                        }
                        catch { }

                        var tuples = await ParseNearestTTMenuAsync(page, btn); // (rawLine, 1, 2)
                        if (tuples != null && tuples.Count > 0)
                        {
                            foreach (var (raw, one, two) in tuples)
                            {
                                var line = NormalizeHcpLine(raw);
                                if (string.IsNullOrWhiteSpace(line)) continue;

                                var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                                if (!string.IsNullOrWhiteSpace(one)) sides["1"] = one.Trim();
                                if (!string.IsNullOrWhiteSpace(two)) sides["2"] = two.Trim();

                                if (sides.Count > 0)
                                    match.TTPlusHandicap[line] = sides;
                            }

                            rowsUpdated++;
                            break; // one dropdown per row is enough
                        }
                    }
                    catch { }
                    finally
                    {
                        try { await btn.ClickAsync(new() { Timeout = 500, Force = true }); } catch { }
                    }
                }
            }

            Console.WriteLine($"[BB/Handicap] Enrichment done. Rows updated: {rowsUpdated}.");
        }

    }
}
