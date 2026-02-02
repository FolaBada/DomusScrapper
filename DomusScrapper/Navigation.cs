using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Playwright;


namespace DomusScrapper
{
    public static partial class DomusScraper
    {
        private static async Task<List<(string Text, string? Href)>> GetSportsRaw(IPage page)
        {
            var a = page.Locator(".card.elemento-competizioni-widget .titolo-accordion a");
            int n = await a.CountAsync();
            var list = new List<(string, string?)>(n);

            for (int i = 0; i < n; i++)
            {
                var link = a.Nth(i);
                string text = (await link.InnerTextAsync()).Trim();
                string? href = null;
                try { href = await link.GetAttributeAsync("href"); } catch { }
                list.Add((text, href));
            }
            return list;
        }

        private static async Task<List<string>> GetAllowedSports(IPage page)
        {
            var raw = await GetSportsRaw(page);

            Console.WriteLine("Sports detected (text | href):");
            foreach (var (t, h) in raw)
                Console.WriteLine($"  - \"{t}\" | {h}");

            var mapped = raw
                .Select(x => CanonicalFromTextOrHref(x.Text, x.Href))
                .Where(x => x != null)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(x => x!)
                .ToList();

            mapped = ReorderToStart(mapped, null);

            return mapped;
        }

        private static bool UrlLooksLikeSport(string url, string canonicalSport)
        {
            var u = (url ?? "").ToLowerInvariant();
            return canonicalSport switch
            {
                "Calcio" => u.Contains("/scommesse/calcio"),
"Pallacanestro" => u.Contains("/scommesse/pallacanestro") || u.Contains("/scommesse/basket"),
                "Tennis" => u.Contains("/scommesse/tennis"),
                "Rugby" => u.Contains("/scommesse/rugby"),
                "Football Americano" => u.Contains("/scommesse/football-americano") || u.Contains("/scommesse/american-football"),
                "Baseball" => u.Contains("/scommesse/baseball"),
                "Hockey su ghiaccio" => u.Contains("/scommesse/hockey-su-ghiaccio") || u.Contains("/scommesse/ice-hockey") || u.Contains("/hockey"), // <-- ADD
                _ => false
            };
        }

     
       
        // Ensure the sidebar is fully rendered / scrolled so we don't miss sports
        private static async Task EnsureAllSportsVisibleAsync(IPage page)
        {
            try
            {
                var container = page.Locator(".elemento-competizioni-widget").First;
                if (await container.IsVisibleAsync(new() { Timeout = 1500 }))
                {
                    for (int i = 0; i < 6; i++)
                    {
                        try { await container.EvaluateAsync("el => el.scrollBy(0, el.clientHeight)"); } catch { }
                        await page.WaitForTimeoutAsync(200);
                    }
                }
            }
            catch { }
        }


        private static async Task LogSiOddsFromPanelAsync(ILocator panel, HashSet<string> seen)
        {
            var items = panel.Locator("div.quota.quota-con-nome");

            int count = 0;
            try { count = await items.CountAsync(); } catch { count = 0; }
            if (count == 0) return;

            for (int i = 0; i < count; i++)
            {
                var item = items.Nth(i);

                string label = "";
                string odd = "";

                try
                {
                    label = (await item.Locator("span").Nth(0).InnerTextAsync()).Trim();
                    odd = (await item.Locator("span").Nth(1).InnerTextAsync()).Trim();
                }
                catch
                {
                    continue;
                }

                if (!label.StartsWith("SI", StringComparison.OrdinalIgnoreCase))
                    continue;

                // de-dupe (same label/odd repeats while scrolling)
                string key = label + "|" + odd;
                if (!seen.Add(key))
                    continue;

                Console.WriteLine($"[Autogoal/SI] {label} => {odd}");
            }
        }





        private static async Task ScrollExpandedPanelGraduallyAndLogSiAsync(IPage page, ILocator panel)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var rows = panel.Locator("div.quota.quota-con-nome");
            await rows.First.WaitForAsync(new() { State = WaitForSelectorState.Visible, Timeout = 12000 });

            string? lastKey = null;
            int stagnant = 0;

            while (stagnant < 6)
            {
                int count = await rows.CountAsync();
                if (count == 0) break;

                // walk visible-ish rows
                for (int i = 0; i < count; i++)
                {
                    var r = rows.Nth(i);
                    await r.ScrollIntoViewIfNeededAsync(); // scroll page so this row is in view
                    await page.WaitForTimeoutAsync(60);

                    await LogSiOddsFromRowAsync(r, seen);
                }

                // attempt to push further down (page scroll)
                var lastRow = rows.Last;
                await lastRow.ScrollIntoViewIfNeededAsync();
                await page.WaitForTimeoutAsync(80);
                await page.Mouse.WheelAsync(0, 1400);
                await page.WaitForTimeoutAsync(180);

                // detect end by watching the last row's text
                try
                {
                    var spans = lastRow.Locator("span");
                    string k = (await spans.Nth(0).InnerTextAsync()).Trim() + "|" + (await spans.Nth(1).InnerTextAsync()).Trim();
                    stagnant = (k == lastKey) ? stagnant + 1 : 0;
                    lastKey = k;
                }
                catch
                {
                    stagnant++;
                }
            }

            // scroll back up using wheel + first row anchor
            await rows.First.ScrollIntoViewIfNeededAsync();
            await page.WaitForTimeoutAsync(120);
            await page.Mouse.WheelAsync(0, -2000);
            await page.WaitForTimeoutAsync(150);
        }



        private static async Task ProcessFirstAutogoalGiocatoreTeamThenPauseAsync(IPage page, ILocator fixtureRoot)
        {
            var row = fixtureRoot;

            try
            {
                await row.WaitForAsync(new() { State = WaitForSelectorState.Visible, Timeout = 20000 });
                await row.ScrollIntoViewIfNeededAsync();
                await page.WaitForTimeoutAsync(150);

                // ✅ EXPAND: click the first team name <p title="..."> (NOT the empty <a>)
                var expander = row.Locator("p[title]").First;
                await expander.WaitForAsync(new() { State = WaitForSelectorState.Visible, Timeout = 20000 });
                await expander.ClickAsync(new() { Timeout = 15000, Force = true, NoWaitAfter = true });
                await page.WaitForTimeoutAsync(350);

                // ✅ PANEL: it’s often not a direct sibling, so grab the next tabella-quote-extra after the row
                // ✅ PANEL: get next tabella-quote-extra fast, or skip this row
                // ✅ PANEL: grab the currently OPEN global panel
                var panel = page.Locator("div.tabella-quote-extra.show").First;

                // fail fast: if no panel opens, skip row
                if (!await panel.IsVisibleAsync(new() { Timeout = 1500 }))
                {
                    Console.WriteLine("[Autogoal] No active odds panel — skipping row.");
                    return;
                }

                var panelEl = await panel.ElementHandleAsync();
                if (panelEl == null)
                {
                    Console.WriteLine("[Autogoal] Active panel ElementHandle null.");
                    return;
                }


                // ✅ SCROLL + LOG (use your existing handle-based scroller)
                // ✅ Find the *actual* scroll container (panel OR parent wrapper OR page)
                var scrollContainer = await FindScrollableAncestorAsync(panelEl);

                // DEBUG: print what we are scrolling
                try
                {
                    var dbg = await scrollContainer.EvaluateAsync<string>(@"
(el) => {
  const cls = (el.className || '').toString();
  return `Scrolling: <${el.tagName.toLowerCase()}> class='${cls}' scrollH=${el.scrollHeight} clientH=${el.clientHeight}`;
}");
                    Console.WriteLine("[Autogoal] " + dbg);
                }
                catch { }

                // ✅ Scroll the correct container down (collect SI) then back up
                await ScrollContainerDownAndUpLoggingSiAsync(page, scrollContainer);
                // ✅ Collapse by clicking the SAME expander again (team <p title>)
                try
                {
                    await row.ScrollIntoViewIfNeededAsync();
                    await page.WaitForTimeoutAsync(120);

                    // re-use same selector that opened it
                    await expander.ClickAsync(new() { Timeout = 8000, Force = true, NoWaitAfter = true });
                    await page.WaitForTimeoutAsync(200);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[Autogoal] Collapse-by-team click failed: " + ex.Message);
                }

                await row.ScrollIntoViewIfNeededAsync();
                await page.WaitForTimeoutAsync(200);

                // Go back to fixture row (page scroll)
                // ✅ After scrolling inside panel, go back to the fixture row (teams)
                await row.ScrollIntoViewIfNeededAsync();
                await page.WaitForTimeoutAsync(250);

                // ✅ Collapse the SAME "Autogol ..." section header that opened this panel
                // panel's id is like: barra-extra-1-1_...
                var panelId = await panel.GetAttributeAsync("id");
                if (!string.IsNullOrWhiteSpace(panelId))
                {
                    // header is the previous sibling div with href="#<id>"
                    var header = page.Locator($"div.titolo-giocate-extra[href='#{panelId}']").First;
                    if (await header.CountAsync() > 0)
                    {
                        await header.ScrollIntoViewIfNeededAsync();
                        await page.WaitForTimeoutAsync(120);
                        await header.ClickAsync(new() { Timeout = 15000, Force = true });
                        await page.WaitForTimeoutAsync(250);
                    }
                }

                // ✅ Final: center the teams row so you visually / logically end at teams
                await page.EvaluateAsync(@"el => el.scrollIntoView({behavior:'instant', block:'center'})", await row.ElementHandleAsync());
                await page.WaitForTimeoutAsync(200);


                Console.WriteLine("[Autogoal] Expanded -> scrolled/logged.");
            }
            catch (Exception ex)
            {
                Console.WriteLine("[Autogoal] Expand/scroll/log failed: " + ex.Message);
            }
        }





        // private static async Task<ILocator?> TryGetNextQuotePanelAsync(ILocator row, int timeoutMs = 1200)
        // {
        //     // "following::" is expensive + waits forever when nothing exists.
        //     // We do a cheap poll: if count stays 0, return null fast.
        //     var panel = row.Locator("xpath=following::*[contains(@class,'tabella-quote-extra')][1]").First;

        //     var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        //     while (DateTime.UtcNow < deadline)
        //     {
        //         try
        //         {
        //             if (await panel.CountAsync() > 0)
        //                 return panel;
        //         }
        //         catch { /* ignore transient DOM errors */ }

        //         await row.Page.WaitForTimeoutAsync(80);
        //     }

        //     return null;
        // }

        // private static async Task<bool> WaitPanelOpenedFastAsync(IPage page, ILocator panel, int timeoutMs = 1200)
        // {
        //     // Wait until panel is "open" with a fast poll instead of a 20s WaitForAsync.
        //     var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);

        //     while (DateTime.UtcNow < deadline)
        //     {
        //         try
        //         {
        //             // attached?
        //             if (await panel.CountAsync() == 0)
        //             {
        //                 await page.WaitForTimeoutAsync(60);
        //                 continue;
        //             }

        //             var h = await panel.EvaluateAsync<double>("el => el.getBoundingClientRect().height");
        //             var cls = await panel.GetAttributeAsync("class") ?? "";

        //             if (cls.Contains("show", StringComparison.OrdinalIgnoreCase) || h > 5)
        //                 return true;
        //         }
        //         catch { /* DOM changing */ }

        //         await page.WaitForTimeoutAsync(80);
        //     }

        //     return false;
        // }





        private static async Task ScrollSiOddsRowByRowFromPanelHandleAsync(IPage page, IElementHandle panelEl)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Ensure panel is in view and is the wheel target
            await panelEl.EvaluateAsync("el => el.scrollIntoView({behavior:'instant', block:'center'})");
            await page.WaitForTimeoutAsync(150);

            var box = await panelEl.BoundingBoxAsync();
            if (box != null)
            {
                await page.Mouse.MoveAsync(box.X + box.Width / 2, box.Y + Math.Min(40, box.Height / 2));
                await page.WaitForTimeoutAsync(80);
            }

            // Start at top
            await panelEl.EvaluateAsync("el => el.scrollTop = 0");
            await page.WaitForTimeoutAsync(150);

            int stagnant = 0;
            int lastScrollTop = -1;

            while (stagnant < 8)
            {
                // --- LOG currently loaded rows ---
                var rows = await panelEl.QuerySelectorAllAsync("div.quota.quota-con-nome");
                foreach (var r in rows)
                {
                    try
                    {
                        var spans = await r.QuerySelectorAllAsync("span");
                        if (spans.Count < 2) continue;

                        var label = (await spans[0].InnerTextAsync()).Trim();
                        var odd = (await spans[1].InnerTextAsync()).Trim();

                        if (!label.StartsWith("SI", StringComparison.OrdinalIgnoreCase))
                            continue;

                        var key = label + "|" + odd;
                        if (seen.Add(key))
                            Console.WriteLine($"[Autogoal/SI] {label} => {odd}");
                    }
                    catch { }
                }

                // --- READ scroll metrics ---
                int scrollTop = await panelEl.EvaluateAsync<int>("el => el.scrollTop");
                int clientH = await panelEl.EvaluateAsync<int>("el => el.clientHeight");
                int scrollH = await panelEl.EvaluateAsync<int>("el => el.scrollHeight");

                // stop if at bottom
                if (scrollTop >= scrollH - clientH - 2)
                    break;

                // --- TRY scrollTop jump ---
                int next = scrollTop + Math.Max(180, (int)(clientH * 0.65));
                await panelEl.EvaluateAsync("(el, y) => el.scrollTop = y", next);
                await page.WaitForTimeoutAsync(180);

                int newScrollTop = await panelEl.EvaluateAsync<int>("el => el.scrollTop");

                // --- FALLBACK: wheel scroll if scrollTop didn't move (this triggers real events) ---
                if (newScrollTop == scrollTop)
                {
                    await page.Mouse.WheelAsync(0, 1200);
                    await page.WaitForTimeoutAsync(220);
                    newScrollTop = await panelEl.EvaluateAsync<int>("el => el.scrollTop");
                }

                if (newScrollTop == lastScrollTop)
                    stagnant++;
                else
                    stagnant = 0;

                lastScrollTop = newScrollTop;
            }

            // --- Scroll back up visibly ---
            for (int i = 0; i < 25; i++)
            {
                int scrollTop = await panelEl.EvaluateAsync<int>("el => el.scrollTop");
                if (scrollTop <= 0) break;

                await page.Mouse.WheelAsync(0, -1200);
                await page.WaitForTimeoutAsync(160);
            }

            // Hard snap to top (safe)
            await panelEl.EvaluateAsync("el => el.scrollTop = 0");
            await page.WaitForTimeoutAsync(150);
        }
        private static async Task<IElementHandle> FindScrollableAncestorAsync(IElementHandle startEl)
        {
            // returns the first ancestor (including itself) that can actually scroll vertically
            var handle = await startEl.EvaluateHandleAsync(@"
(el) => {
  function isScrollable(x){
    if(!x) return false;
    const st = getComputedStyle(x);
    const oy = st.overflowY;
    const canScroll = (oy === 'auto' || oy === 'scroll' || oy === 'overlay') && x.scrollHeight > x.clientHeight + 2;
    return canScroll;
  }
  let cur = el;
  for (let i=0; i<20 && cur; i++){
    if (isScrollable(cur)) return cur;
    cur = cur.parentElement;
  }
  // fallback: page scroller
  return document.scrollingElement || document.documentElement;
}", startEl);

            return handle.AsElement()!;
        }
        private static async Task ScrollContainerDownAndUpLoggingSiAsync(IPage page, IElementHandle containerEl)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Bring container into view
            await containerEl.EvaluateAsync("el => el.scrollIntoView({behavior:'instant', block:'center'})");
            await page.WaitForTimeoutAsync(150);

            // Move mouse over the container (so wheel affects it)
            var box = await containerEl.BoundingBoxAsync();
            if (box != null)
            {
                await page.Mouse.MoveAsync(box.X + box.Width / 2, box.Y + Math.Min(40, box.Height / 2));
                await page.WaitForTimeoutAsync(80);
            }

            // Start at top
            await containerEl.EvaluateAsync("el => el.scrollTop = 0");
            await page.WaitForTimeoutAsync(150);

            int stagnant = 0;
            int lastTop = -1;

            // ---------- SCROLL DOWN (VISIBLE) + LOG ----------
            while (stagnant < 10)
            {
                // log all visible SI rows currently in DOM
                var rowHandles = await QueryRowsAsync(containerEl);
                foreach (var rh in rowHandles)
                {
                    try
                    {
                        var spans = await rh.QuerySelectorAllAsync("span");
                        if (spans.Count < 2) continue;

                        var label = (await spans[0].InnerTextAsync()).Trim();
                        var odd = (await spans[1].InnerTextAsync()).Trim();
                        if (!label.StartsWith("SI", StringComparison.OrdinalIgnoreCase)) continue;

                        var key = label + "|" + odd;
                        if (seen.Add(key))
                            Console.WriteLine($"[Autogoal/SI] {label} => {odd}");
                    }
                    catch { }
                }

                // read scrollTop before wheel
                int top = await containerEl.EvaluateAsync<int>("el => el.scrollTop");
                int ch = await containerEl.EvaluateAsync<int>("el => el.clientHeight");
                int sh = await containerEl.EvaluateAsync<int>("el => el.scrollHeight");

                // stop at bottom
                if (top >= sh - ch - 2) break;

                // WHEEL scroll (this is what you want to SEE)
                await page.Mouse.WheelAsync(0, 1400);
                await page.WaitForTimeoutAsync(180);

                int newTop = await containerEl.EvaluateAsync<int>("el => el.scrollTop");

                if (newTop == lastTop) stagnant++;
                else stagnant = 0;

                lastTop = newTop;
            }

            // ---------- SCROLL BACK UP (VISIBLE) ----------
            for (int i = 0; i < 30; i++)
            {
                int top = await containerEl.EvaluateAsync<int>("el => el.scrollTop");
                if (top <= 0) break;

                await page.Mouse.WheelAsync(0, -1600);
                await page.WaitForTimeoutAsync(140);
            }

            // snap top
            await containerEl.EvaluateAsync("el => el.scrollTop = 0");
            await page.WaitForTimeoutAsync(150);
        }


        private static async Task<IReadOnlyList<IElementHandle>> QueryRowsAsync(IElementHandle containerEl)
        {
            return await containerEl.QuerySelectorAllAsync("div.quota.quota-con-nome");
        }


        private static async Task ScrollSiOddsRowByRowAsync(IPage page, ILocator panel)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // keep panel in view and make it the active scroll container
            await panel.ScrollIntoViewIfNeededAsync();
            await panel.HoverAsync();
            await page.WaitForTimeoutAsync(200);

            // start at top of the panel
            try { await panel.EvaluateAsync("el => el.scrollTop = 0"); } catch { }
            await page.WaitForTimeoutAsync(200);

            int lastScrollTop = -1;
            int noMove = 0;

            for (int step = 0; step < 200; step++)
            {
                // log currently loaded rows
                var rows = panel.Locator("div.quota.quota-con-nome");
                int count = 0;
                try { count = await rows.CountAsync(); } catch { count = 0; }

                for (int i = 0; i < count; i++)
                    await LogSiOddsFromRowAsync(rows.Nth(i), seen);

                // scroll INSIDE the panel (row-ish step)
                int scrollTop = 0, clientH = 0, scrollH = 0;
                try
                {
                    scrollTop = await panel.EvaluateAsync<int>("el => el.scrollTop");
                    clientH = await panel.EvaluateAsync<int>("el => el.clientHeight");
                    scrollH = await panel.EvaluateAsync<int>("el => el.scrollHeight");
                }
                catch { break; }

                // if we're already at bottom, stop
                if (scrollTop >= scrollH - clientH - 2)
                    break;

                int next = scrollTop + Math.Max(120, (int)(clientH * 0.55));
                if (next > scrollH - clientH) next = scrollH - clientH;

                try { await panel.EvaluateAsync("(el, y) => el.scrollTop = y", next); } catch { }
                await page.WaitForTimeoutAsync(220);

                int newScrollTop = 0;
                try { newScrollTop = await panel.EvaluateAsync<int>("el => el.scrollTop"); } catch { break; }

                if (newScrollTop == lastScrollTop)
                    noMove++;
                else
                    noMove = 0;

                lastScrollTop = newScrollTop;

                // if panel stops moving for a few steps, we’re done
                if (noMove >= 5)
                    break;
            }

            // final pass at the bottom
            await LogSiOddsFromPanelAsync(panel, seen);
        }

        private static async Task LogSiOddsFromRowAsync(ILocator row, HashSet<string> seen)
        {
            try
            {
                var spans = row.Locator("span");
                if (await spans.CountAsync() < 2) return;

                string label = (await spans.Nth(0).InnerTextAsync()).Trim();
                string odd = (await spans.Nth(1).InnerTextAsync()).Trim();

                if (!label.StartsWith("SI", StringComparison.OrdinalIgnoreCase))
                    return;

                string key = label + "|" + odd;
                if (!seen.Add(key))
                    return;

                Console.WriteLine($"[Autogoal/SI] {label} => {odd}");
            }
            catch { }
        }

        private static async Task SafeClickTeamNameAsync(IPage page, ILocator row, string teamTitle)
        {
            var teamP = row.Locator($"p[title=\"{EscapeCssAttr(teamTitle)}\"]").First;

            await teamP.WaitForAsync(new() { State = WaitForSelectorState.Visible, Timeout = 8000 });
            await teamP.ScrollIntoViewIfNeededAsync();
            await page.WaitForTimeoutAsync(120);

            var box = await teamP.BoundingBoxAsync();
            if (box == null)
                throw new Exception($"Team element bounding box is null for: {teamTitle}");

            float x = box.X + (box.Width / 2f);
            float y = box.Y + (box.Height / 2f);

            await page.Mouse.MoveAsync(x, y);
            await page.WaitForTimeoutAsync(50);
            await page.Mouse.ClickAsync(x, y, new() { ClickCount = 1, Delay = 20 });
        }


        private static string EscapeCssAttr(string value)
        {
            return value.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }


        private static async Task ScrollMarketHeaderAsync(IPage page)
        {
            var marketHeader = page
                .Locator("div.filter.Zprincipali[data-id='a-2808']")
                .First;

            var handle = await marketHeader.ElementHandleAsync();
            if (handle == null) return;

            await page.EvaluateAsync(
                @"el => el.scrollIntoView({ behavior: 'instant', block: 'start' })",
                handle
            );
        }

        private sealed class LeagueEntry
        {
            public string Country { get; init; } = "";
            public string League { get; init; } = "";
        }


        private static async Task ScrollRowToCenterAsync(IPage page, ILocator row)
        {
            var handle = await row.ElementHandleAsync();
            if (handle == null) return;

            await page.EvaluateAsync(
                @"el => el.scrollIntoView({ behavior: 'instant', block: 'center' })",
                handle
            );
        }





        private static async Task ClickLeagueAndLoadOdds(IPage page, string leagueName, bool pauseAfterLoad = false)
        {
            Console.WriteLine($"Clicking '{leagueName}' and loading fixtures...");
            Console.WriteLine($"Clicking league: {leagueName}");

            // 🔁 CLICK ONE LEAGUE LABEL
            var leagueLabel = page
                .Locator("label.custom-control-label", new PageLocatorOptions
                {
                    HasTextString = leagueName
                })
                .First;

            await leagueLabel.WaitForAsync(new() { State = WaitForSelectorState.Visible, Timeout = 8000 });
            await leagueLabel.ScrollIntoViewIfNeededAsync();
            await HandleRandomPopup(page);
            await leagueLabel.ClickAsync();
            await page.WaitForTimeoutAsync(600);
            // ▶ CLICK PLAY BUTTON (same behavior as header-based flow)
            var arrowButton = page.Locator(".widget-sel a:has(i.fas.fa-play)").First;

            // wait until ▶ becomes enabled after league selection
            for (int i = 0; i < 12; i++)
            {
                var disabled = await arrowButton.GetAttributeAsync("href-disabled");
                if (disabled == null)
                    break;

                await page.WaitForTimeoutAsync(250);
            }

            await arrowButton.WaitForAsync(new() { State = WaitForSelectorState.Visible, Timeout = 8000 });

            if (!await arrowButton.IsEnabledAsync())
            {
                Console.WriteLine("▶ play button still disabled after league click — skipping league.");
                return;
            }

            await arrowButton.ScrollIntoViewIfNeededAsync();
            await arrowButton.HoverAsync();
            await arrowButton.ClickAsync();
            await page.WaitForTimeoutAsync(1200);


        }
    }
}
