using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Playwright;

namespace DomusScrapper
{
    public static partial class DomusScraper
    {
        // =========================================================
        // MATCH MODE – GIOCATORI (SAFE, OPTIONAL MARKETS)
        // =========================================================
        private static async Task<
            Dictionary<string,
                Dictionary<string,
                    Dictionary<string,
                        Dictionary<string, string>>>?>>
        HandleMatchMode_GiocatoriAsync(
            IPage page,
            int pauseMs = 2000
        )
        {
            Console.WriteLine("🎯 Match mode detected");

            var overlay = page.Locator("#xs-event-overlay-container").First;

            // -------------------------------------------------
            // 1️⃣ GIOCATORI BUTTON (OPTIONAL)
            // -------------------------------------------------
            var giocatoriBtn = overlay
                .Locator("div.elemento-macro.pointer[data-id='m-244']")
                .First;

            try
            {
                await giocatoriBtn.WaitForAsync(new() { Timeout = 5000 });
            }
            catch
            {
                Console.WriteLine("⏭ Giocatori macro not found after wait");
                await SafeCloseOverlayAsync(page);
                return null;
            }


            Console.WriteLine("➡ Clicking Giocatori");
            await page.WaitForTimeoutAsync(400);

            await giocatoriBtn.ScrollIntoViewIfNeededAsync();
            await giocatoriBtn.ClickAsync(new() { Force = true });
            await page.WaitForTimeoutAsync(600);

            var result =
                new Dictionary<string,
                    Dictionary<string,
                        Dictionary<string,
                            Dictionary<string, string>>>>(
                    StringComparer.OrdinalIgnoreCase);

            // -------------------------------------------------
            // 2️⃣ MARKETS (ALL OPTIONAL, SAME GUARD)
            // -------------------------------------------------
            await TryMarketAsync(page, overlay, result, "marcatore", "a-2544");
            // await TryMarketAsync(page, overlay, result, "marcatore_duo",  "a-2671");
            // await TryMarketAsync(page, overlay, result, "quasi_marcatore","a-3087");
            // await TryMarketAsync(page, overlay, result, "cartellino",     "a-2526");

            await page.WaitForTimeoutAsync(pauseMs);

            // -------------------------------------------------
            // CLOSE OVERLAY
            // -------------------------------------------------
            await SafeCloseOverlayAsync(page);

            return result.Count == 0 ? null : result;
        }

        // =========================================================
        // SAFE MARKET HANDLER (NO TIMEOUTS)
        // =========================================================
        private static async Task TryMarketAsync(
            IPage page,
            ILocator overlay,
            Dictionary<string,
                Dictionary<string,
                    Dictionary<string,
                        Dictionary<string, string>>>> target,
            string marketKey,
            string dataId
        )
        {
            Console.WriteLine($"➡ Checking {marketKey}");

            var macro = overlay
                .Locator($"div.elemento-macro.pointer[data-id='{dataId}']")
                .First;

            if (!await macro.IsVisibleAsync(new() { Timeout = 1200 }))
            {
                Console.WriteLine($"↪ {marketKey} not available");
                return;
            }

            await macro.ScrollIntoViewIfNeededAsync();
            await macro.ClickAsync(new() { Force = true });
            await page.WaitForTimeoutAsync(600);

            var extracted = await ExtractGiocatoriGenericAsync(page, marketKey);

            if (extracted.Count > 0)
            {
                target[marketKey] = extracted[marketKey];
                Console.WriteLine($"✅ {marketKey} extracted");
            }
            else
            {
                Console.WriteLine($"↪ {marketKey} empty");
            }
        }

        // =========================================================
        // GENERIC EXTRACTION (USED BY ALL MARKETS)
        // =========================================================
        private static async Task<
            Dictionary<string,
                Dictionary<string,
                    Dictionary<string,
                        Dictionary<string, string>>>>>
        ExtractGiocatoriGenericAsync(
            IPage page,
            string marketKey
        )
        {
            var result =
                new Dictionary<string,
                    Dictionary<string,
                        Dictionary<string,
                            Dictionary<string, string>>>>(
                    StringComparer.OrdinalIgnoreCase);

            result[marketKey] = new(StringComparer.OrdinalIgnoreCase);

            var accordions =
                page.Locator("div.titolo-giocate-extra[role='button']");
            int count = await accordions.CountAsync();

            for (int i = 0; i < count; i++)
            {
                var header = accordions.Nth(i);

                string title;
                try { title = (await header.InnerTextAsync()).Trim(); }
                catch { continue; }

                // PLAYER + TEAM
                var m = Regex.Match(title, @"^(.*?)\s+\((.*?)\)",
                    RegexOptions.IgnoreCase);
                if (!m.Success) continue;

                string player = m.Groups[1].Value.Trim();
                string team = m.Groups[2].Value.Trim();

                var cls = await header.GetAttributeAsync("class") ?? "";
                if (cls.Contains("collapsed", StringComparison.OrdinalIgnoreCase))
                {
                    await header.ClickAsync(new() { Force = true });
                    await page.WaitForTimeoutAsync(200);
                }

                var container = header.Locator(
                    "xpath=following-sibling::div[contains(@class,'tabella-quote-extra')]");

                if (!await container.IsVisibleAsync())
                    continue;

                if (!result[marketKey].ContainsKey(team))
                    result[marketKey][team] =
                        new(StringComparer.OrdinalIgnoreCase);

                if (!result[marketKey][team].ContainsKey(player))
                    result[marketKey][team][player] =
                        new(StringComparer.OrdinalIgnoreCase);

                var quotes = container.Locator("div.quota");
                int qCount = await quotes.CountAsync();

                for (int q = 0; q < qCount; q++)
                {
                    try
                    {
                        var spans = quotes.Nth(q).Locator("span");
                        if (await spans.CountAsync() < 2) continue;

                        string label = (await spans.Nth(0).InnerTextAsync()).Trim();
                        string odd = (await spans.Nth(1).InnerTextAsync()).Trim();

                        result[marketKey][team][player][label] = odd;
                    }
                    catch { }
                }
            }

            return result;
        }

        // =========================================================
        // SAFE OVERLAY CLOSE (NEVER BREAKS FLOW)
        // =========================================================
        private static async Task SafeCloseOverlayAsync(IPage page)
        {
            Console.WriteLine("❌ Closing match overlay");

            try
            {
                var overlay = page.Locator("#xs-event-overlay-container").First;
                var closeBtn = overlay
                    .Locator(".xs_eventOverlay__Header__title__closeButton")
                    .First;

                if (await closeBtn.IsVisibleAsync(new() { Timeout = 1500 }))
                {
                    await closeBtn.ClickAsync(new() { Force = true });
                }
                else
                {
                    await page.Keyboard.PressAsync("Escape");
                }
            }
            catch
            {
                try
                {
                    await page.Keyboard.PressAsync("Escape");
                }
                catch { }
            }

            await page.WaitForTimeoutAsync(600);
        }
    }
}
