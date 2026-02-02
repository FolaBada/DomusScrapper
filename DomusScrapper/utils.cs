using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Playwright;

namespace DomusScrapper
{
    public static partial class DomusScraper
    {
      private static string MakeSafeFilePart(string s)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var cleaned = string.Join("_", s.Split(invalid, StringSplitOptions.RemoveEmptyEntries)).Trim('_');
            return Regex.Replace(cleaned, "_{2,}", "_");
        }

  

     
        // =========================
        // Keep a target element reliably in view (USED ONLY FOR AF/BB enrichment)
        // =========================
        private static async Task KeepInViewAsync(IPage page, ILocator target)
        {
            try
            {
                await target.ScrollIntoViewIfNeededAsync();
                await page.WaitForTimeoutAsync(120);
                var handle = await target.ElementHandleAsync();
                if (handle != null)
                {
                    await page.EvaluateAsync(@"(el) => {
                        try { el.scrollIntoView({block:'center', inline:'center', behavior:'instant'}); } catch {}
                    }", handle);
                }
            }
            catch { }
        }
   
          private static async Task OpenOUFilterFromFirstFixtureAsync(IPage page)
        {
            await HandleRandomPopup(page);

            // 1) Get the list of fixture DOM nodes
            var rowLoc = page.Locator(".tabellaQuoteSquadre");
            int rowCount = 0; try { rowCount = await rowLoc.CountAsync(); } catch { }
            if (rowCount == 0) return;

            // 2) Find the actual scrollable container that holds fixtures
            var scroller = await GetMainScrollerAsync(page);

            // 3) From (likely) bottom → walk UP to the first fixture (center it), without going to page top
            for (int i = rowCount - 1; i >= 0; i--)
            {
                var handle = await rowLoc.Nth(i).ElementHandleAsync();
                if (handle == null) continue;
                await ScrollFixtureIntoViewAsync(page, handle, scroller);
            }

            // 4) Now the first fixture should be near the top. Ensure the *first fixture* is centered.
            var first = await rowLoc.Nth(0).ElementHandleAsync();
            if (first != null)
                await ScrollFixtureIntoViewAsync(page, first, scroller);

            // 5) If O/U filter visible here, click it; otherwise walk DOWN fixture-by-fixture until it appears
            if (!await ClickVisibleOUFilterAsync(page))
            {
                // Re-snapshot in case virtualization changed the DOM
                rowCount = 0; try { rowCount = await rowLoc.CountAsync(); } catch { }
                for (int i = 0; i < rowCount; i++)
                {
                    var handle = await rowLoc.Nth(i).ElementHandleAsync();
                    if (handle == null) continue;

                    await ScrollFixtureIntoViewAsync(page, handle, scroller);

                    if (await ClickVisibleOUFilterAsync(page))
                        break;
                }
            }
        }

        private static async Task<IElementHandle?> GetMainScrollerAsync(IPage page)
        {
            try
            {
                var h = await page.EvaluateHandleAsync(@"() => {
          const isScrollable = el => {
            if (!el) return false;
            const s = getComputedStyle(el);
            return (s.overflowY === 'auto' || s.overflowY === 'scroll') && el.scrollHeight > el.clientHeight;
          };
          // site usually wraps list in this block
          const pref = document.querySelector('#primo-blocco-sport');
          if (isScrollable(pref)) return pref;

          // nearest scrollable ancestor of a row
          const row = document.querySelector('.tabellaQuoteSquadre');
          let p = row ? row.parentElement : null;
          while (p) { if (isScrollable(p)) return p; p = p.parentElement; }

          // fallback: document scroller
          return document.scrollingElement || document.documentElement || document.body;
        }");
                return h.AsElement();
            }
            catch { return null; }
        }

        private static async Task ScrollFixtureIntoViewAsync(IPage page, IElementHandle row, IElementHandle? scroller)
        {
            try
            {
                // center the row (works even with sticky headers)
                await page.EvaluateAsync(@"el => { try{ el.scrollIntoView({block:'center', inline:'nearest', behavior:'instant'}); }catch{} }", row);
            }
            catch { }

            // small nudge to make observers update sticky toolbars
            try
            {
                if (scroller != null)
                    await page.EvaluateAsync("el => { try { el.scrollBy(0, 80); } catch {} }", scroller);
                else
                    await page.Mouse.WheelAsync(0, 80);
            }
            catch { }

            await page.WaitForTimeoutAsync(70);
        }

        private static ILocator OUFilterCandidates(IPage page)
        {
            // Prefer the data-id (a-606). Fallback to text "Under/Over".
            // Combined as a single selector with a comma.
            return page.Locator("div.filter.Zprincipali[data-id='a-606'], div.filter.Zprincipali:has-text(\"Under/Over\")");
        }

        private static async Task<bool> ClickVisibleOUFilterAsync(IPage page)
        {
            await HandleRandomPopup(page);

            var candidates = OUFilterCandidates(page);

            int count = 0; try { count = await candidates.CountAsync(); } catch { }
            if (count == 0) return false;

            // Pick the top-most visible candidate to avoid strict-mode collisions
            int bestIdx = -1;
            double bestTop = double.PositiveInfinity;

            for (int i = 0; i < count; i++)
            {
                var cand = candidates.Nth(i);
                if (!await cand.IsVisibleAsync(new() { Timeout = 250 })) continue;

                var h = await cand.ElementHandleAsync();
                if (h == null) continue;

                var box = await h.BoundingBoxAsync();
                if (box == null) continue;

                if (box.Y >= 0 && box.Y < bestTop)
                {
                    bestTop = box.Y;
                    bestIdx = i;
                }
            }

            if (bestIdx < 0)
            {
                for (int i = 0; i < count; i++)
                {
                    if (await candidates.Nth(i).IsVisibleAsync(new() { Timeout = 250 }))
                    {
                        bestIdx = i;
                        break;
                    }
                }
                if (bestIdx < 0) return false;
            }

            var target = candidates.Nth(bestIdx);

            try
            {
                await target.ScrollIntoViewIfNeededAsync();
                await target.ClickAsync(new() { Timeout = 1500 });

                // Verify an O/U dropdown is now available somewhere in fixtures
                var anyOU = page.Locator(
                    ".tabellaQuoteSquadre button.dropdown-toggle:has(span.uo-selezionato), " +
                    ".tabellaQuoteSquadre .gridInterernaQuotazioni button.dropdown-toggle");
                return await anyOU.IsVisibleAsync(new() { Timeout = 800 });
            }
            catch
            {
                // JS-dispatch fallback for weird overlays
                try
                {
                    var h = await target.ElementHandleAsync();
                    if (h != null)
                    {
                        await page.EvaluateAsync("el => el && el.dispatchEvent(new MouseEvent('click',{bubbles:true,cancelable:true,view:window}))", h);
                        var anyOU = page.Locator(
                            ".tabellaQuoteSquadre button.dropdown-toggle:has(span.uo-selezionato), " +
                            ".tabellaQuoteSquadre .gridInterernaQuotazioni button.dropdown-toggle");
                        return await anyOU.IsVisibleAsync(new() { Timeout = 800 });
                    }
                }
                catch { }
                return false;
            }
        }
       private static async Task<bool> OpenDropdownNearAsync(IPage page, ILocator toggle)
        {

            try
            {
                var cls = await toggle.GetAttributeAsync("class");
                if (!string.IsNullOrEmpty(cls) && cls.Contains("dropdown-toggle-no-arrow", StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            catch { }
            // Bring it into view and try a normal click first
            try { await toggle.ScrollIntoViewIfNeededAsync(); } catch { }
            await page.WaitForTimeoutAsync(60);

            // 1) standard click
            try
            {
                await toggle.ClickAsync(new() { Timeout = 1200 });
                try { await page.WaitForSelectorAsync(".dropdown-menu.show", new() { Timeout = 800, State = WaitForSelectorState.Visible }); } catch { }
                // if any menu is visible, we’re good — the nearest one will be parsed by your existing parser
                if (await page.Locator(".dropdown-menu.show").IsVisibleAsync(new() { Timeout = 200 })) return true;
            }
            catch { /* fall through */ }

            // 2) JS dispatch (beats overlay/strict-mode issues)
            try
            {
                var h = await toggle.ElementHandleAsync();
                if (h != null)
                {
                    await page.EvaluateAsync("el => el && el.dispatchEvent(new MouseEvent('click',{bubbles:true,cancelable:true,view:window}))", h);
                    try { await page.WaitForSelectorAsync(".dropdown-menu.show", new() { Timeout = 800, State = WaitForSelectorState.Visible }); } catch { }
                    if (await page.Locator(".dropdown-menu.show").IsVisibleAsync(new() { Timeout = 200 })) return true;
                }
            }
            catch { /* fall through */ }

            // 3) Coordinate click fallback
            try
            {
                var h = await toggle.ElementHandleAsync();
                var box = await h?.BoundingBoxAsync();
                if (box != null)
                {
                    await page.Mouse.MoveAsync(box.X + box.Width / 2, box.Y + box.Height / 2);
                    await page.Mouse.DownAsync();
                    await page.Mouse.UpAsync();
                    try { await page.WaitForSelectorAsync(".dropdown-menu.show", new() { Timeout = 800, State = WaitForSelectorState.Visible }); } catch { }
                    if (await page.Locator(".dropdown-menu.show").IsVisibleAsync(new() { Timeout = 200 })) return true;
                }
            }
            catch { }

            return false;
        }



        private static async Task<bool> ClickHK_OUFilter_BottomStartAsync(IPage page)
        {
            await HandleRandomPopup(page);

            // ---- Helpers (scoped) ----
            async Task<bool> VerifyOpenedAsync()
            {
                try
                {
                    var anyOU = page.Locator(
                        ".tabellaQuoteSquadre button.dropdown-toggle:has(span.uo-selezionato), " +
                        ".tabellaQuoteSquadre .gridInterernaQuotazioni button.dropdown-toggle");
                    return await anyOU.IsVisibleAsync(new() { Timeout = 700 });
                }
                catch { return false; }
            }

            async Task<IReadOnlyList<IElementHandle>> GetRowsAsync()
            {
                var loc = page.Locator(".tabellaQuoteSquadre");
                int count = 0; try { count = await loc.CountAsync(); } catch { }
                var list = new List<IElementHandle>(Math.Max(0, count));
                for (int i = 0; i < count; i++)
                {
                    var h = await loc.Nth(i).ElementHandleAsync();
                    if (h != null) list.Add(h);
                }
                return list;
            }

            async Task ScrollFixtureIntoViewAsync(IElementHandle row)
            {
                try
                {
                    await page.EvaluateAsync(@"(el) => {
                try { el.scrollIntoView({ block: 'center', inline: 'nearest', behavior: 'instant' }); } catch {}
            }", row);
                }
                catch { }
                try { await page.Mouse.WheelAsync(0, 40); } catch { }
                await page.WaitForTimeoutAsync(70);
            }

            async Task EnsureAtTopAsync()
            {
                for (int i = 0; i < 30; i++)
                {
                    int top = 0;
                    try
                    {
                        top = await page.EvaluateAsync<int>(
                            "() => (document.scrollingElement||document.documentElement||document.body).scrollTop|0");
                    }
                    catch { }
                    if (top <= 2) return;
                    try { await page.Mouse.WheelAsync(0, -400); } catch { }
                    await page.WaitForTimeoutAsync(60);
                }
            }

            async Task<ILocator?> PickClosestVisibleTileAsync()
            {
                // Prefer data-id match; fallback to text-only
                var candidates = page.Locator("div.filter.Zprincipali[data-id='a-606']")
                                     .Filter(new() { HasTextString = "Under/Over" });
                if (await candidates.CountAsync() == 0)
                    candidates = page.Locator("div.filter.Zprincipali")
                                     .Filter(new() { HasTextString = "Under/Over" });

                int count = 0; try { count = await candidates.CountAsync(); } catch { }
                if (count == 0) return null;

                int bestIdx = -1;
                double bestTop = double.PositiveInfinity;

                for (int i = 0; i < count; i++)
                {
                    var cand = candidates.Nth(i);
                    if (!await cand.IsVisibleAsync(new() { Timeout = 250 })) continue;

                    var handle = await cand.ElementHandleAsync();
                    if (handle == null) continue;

                    var box = await handle.BoundingBoxAsync();
                    if (box == null) continue;

                    if (box.Y >= 0 && box.Y < bestTop)
                    {
                        bestTop = box.Y;
                        bestIdx = i;
                    }
                }

                if (bestIdx >= 0) return candidates.Nth(bestIdx);

                // Last resort: first visible
                for (int i = 0; i < count; i++)
                {
                    var cand = candidates.Nth(i);
                    if (await cand.IsVisibleAsync(new() { Timeout = 250 })) return cand;
                }
                return null;
            }

            // ---- Start from bottom (after 1/2 extraction), walk UP fixture-by-fixture ----
            var rows = await GetRowsAsync();
            if (rows.Count == 0) return false;

            // scroller diagnostics
            IJSHandle? sc = null;
            try { sc = await page.EvaluateHandleAsync("() => (document.scrollingElement||document.documentElement||document.body)"); } catch { }
            var scTop = sc != null ? await page.EvaluateAsync<int>("el => el.scrollTop|0", sc) : -1;
            var scMax = sc != null ? await page.EvaluateAsync<int>("el => (el.scrollHeight - el.clientHeight)|0", sc) : -1;
            Console.WriteLine($"[HK] scroller top={scTop} max={scMax}, rows={rows.Count}");

            for (int i = rows.Count - 1; i >= 0; i--)
                await ScrollFixtureIntoViewAsync(rows[i]);

            // make sure we truly reach top (without snap)
            await EnsureAtTopAsync();
            try { await page.EvaluateAsync("() => document.body?.click()"); } catch { }
            await page.WaitForTimeoutAsync(120);

            // re-snapshot (virtualization at top)
            rows = await GetRowsAsync();
            if (rows.Count == 0) return false;

            var tileByDataIdOrText = page.Locator("div.filter.Zprincipali[data-id='a-606']").Filter(new() { HasTextString = "Under/Over" });
            var tileByTextOnly = page.Locator("div.filter.Zprincipali").Filter(new() { HasTextString = "Under/Over" });

            // Walk DOWN until any O/U tile is visible
            bool seen = await tileByDataIdOrText.IsVisibleAsync(new() { Timeout = 150 }) ||
                        await tileByTextOnly.IsVisibleAsync(new() { Timeout = 150 });

            for (int i = 0; i < rows.Count && !seen; i++)
            {
                await ScrollFixtureIntoViewAsync(rows[i]);
                try { await page.Mouse.WheelAsync(0, 60); } catch { }
                await page.WaitForTimeoutAsync(70);

                seen = await tileByDataIdOrText.IsVisibleAsync(new() { Timeout = 150 }) ||
                       await tileByTextOnly.IsVisibleAsync(new() { Timeout = 150 });
            }

            if (!seen)
            {
                // extra nudges
                for (int k = 0; k < 6 && !seen; k++)
                {
                    try { await page.Mouse.WheelAsync(0, 140); } catch { }
                    await page.WaitForTimeoutAsync(80);
                    seen = await tileByDataIdOrText.IsVisibleAsync(new() { Timeout = 150 }) ||
                           await tileByTextOnly.IsVisibleAsync(new() { Timeout = 150 });
                }
            }

            if (!seen) return false;

            // ---- Click exactly ONE tile (dedupe strict-mode) ----
            try
            {
                var target = await PickClosestVisibleTileAsync();
                if (target != null)
                {
                    await target.ScrollIntoViewIfNeededAsync();
                    await target.ClickAsync(new() { Timeout = 1500 });
                    await page.WaitForTimeoutAsync(150);
                    if (await VerifyOpenedAsync()) return true;
                }
            }
            catch { /* continue to fallbacks */ }

            // JS-click fallback on chosen element
            try
            {
                var chosen = await page.EvaluateHandleAsync(@"() => {
            const vis = el => {
              if (!el) return false;
              const s = getComputedStyle(el), r = el.getBoundingClientRect();
              return s.visibility !== 'hidden' && s.display !== 'none' && r.width > 0 && r.height > 0;
            };
            const tiles = [...document.querySelectorAll('div.filter.Zprincipali[data-id=""a-606""]')]
              .filter(t => (t.textContent||'').includes('Under/Over') && vis(t));
            if (!tiles.length) return null;
            tiles.sort((a,b) => a.getBoundingClientRect().top - b.getBoundingClientRect().top);
            return tiles[0];
        }");
                if (chosen != null)
                {
                    await page.EvaluateAsync(@"el => el && el.dispatchEvent(new MouseEvent('click', {bubbles:true,cancelable:true,view:window}))", chosen);
                    await page.WaitForTimeoutAsync(150);
                    if (await VerifyOpenedAsync()) return true;
                }
            }
            catch { }

            // Coordinate click fallback
            try
            {
                var candidates = page.Locator("div.filter.Zprincipali[data-id='a-606']")
                                     .Filter(new() { HasTextString = "Under/Over" });
                int c = 0; try { c = await candidates.CountAsync(); } catch { }
                for (int i = 0; i < c; i++)
                {
                    var cand = candidates.Nth(i);
                    if (!await cand.IsVisibleAsync(new() { Timeout = 250 })) continue;
                    var h = await cand.ElementHandleAsync();
                    var box = await h?.BoundingBoxAsync();
                    if (box == null) continue;

                    await page.Mouse.MoveAsync(box.X + box.Width / 2, box.Y + box.Height / 2);
                    await page.Mouse.DownAsync();
                    await page.Mouse.UpAsync();
                    await page.WaitForTimeoutAsync(150);
                    if (await VerifyOpenedAsync()) return true;
                    break; // clicked one; stop trying others
                }
            }
            catch { }

            return false;
        }

     private static async Task<ILocator?> FindRowOUToggleAsync(ILocator rowContainer)
        {
            // Prefer a toggle that shows the selected O/U line and is a real dropdown (has arrow)
            var btn = rowContainer.Locator("button.dropdown-toggle:not(.dropdown-toggle-no-arrow):has(span.uo-selezionato)");
            if (await btn.IsVisibleAsync(new() { Timeout = 400 })) return btn;

            // Generic dropdown toggles in the odds grid (exclude no-arrow)
            btn = rowContainer.Locator(".gridInterernaQuotazioni button.dropdown-toggle:not(.dropdown-toggle-no-arrow)");
            if (await btn.IsVisibleAsync(new() { Timeout = 400 })) return btn;

            // Last resort (still exclude no-arrow)
            btn = rowContainer.Locator("button.dropdown-toggle:not(.dropdown-toggle-no-arrow)");
            if (await btn.IsVisibleAsync(new() { Timeout = 400 })) return btn;

            return null; // no dropdown present; inline only
        }

       }
}
