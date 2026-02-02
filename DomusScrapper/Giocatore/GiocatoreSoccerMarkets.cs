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
        // MATCH MODE – GIOCATORI (returns GiocatoreCalcio structure)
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
            // 1️⃣ Check if GIOCATORI exists
            // -------------------------------------------------
            var giocatoriBtn = overlay
                .Locator("div.elemento-macro.pointer[data-id='m-244']")
                .First;

            try
            {
                await giocatoriBtn.WaitForAsync(new()
                {
                    Timeout = 3000,
                    State = WaitForSelectorState.Visible
                });
            }
          catch
{
    Console.WriteLine("⏭ No Giocatori market for this match, skipping");

    // 🔒 Close overlay ONLY if it actually exists
  Console.WriteLine("↩ Closing match overlay after missing Giocatori");

try
{
    await CloseMatchOverlayAsync(page);
}
catch
{
    Console.WriteLine("⚠ Overlay close failed, forcing ESC");
    try
    {
        await page.Keyboard.PressAsync("Escape");
        await page.WaitForTimeoutAsync(500);
    }
    catch { }
}

return null;

}


            // -------------------------------------------------
            // Click GIOCATORI
            // -------------------------------------------------
            Console.WriteLine("➡ Clicking Giocatori");
            await giocatoriBtn.ScrollIntoViewIfNeededAsync();
            await giocatoriBtn.ClickAsync(new() { Force = true });
            await page.WaitForTimeoutAsync(800);

            // -------------------------------------------------
            // MARCATORE
            // -------------------------------------------------
            Console.WriteLine("➡ Selecting Marcatore market");

            var marcatoreMacro = overlay
                .Locator("div.elemento-macro.pointer[data-id='a-2544']")
                .First;

            await marcatoreMacro.WaitForAsync(new()
            {
                Timeout = 6000,
                State = WaitForSelectorState.Visible
            });

            await marcatoreMacro.ScrollIntoViewIfNeededAsync();
            await marcatoreMacro.ClickAsync(new() { Force = true });
            await page.WaitForTimeoutAsync(800);

            var result = await ExtractGiocatoriMarcatoreAsync(page, "marcatore");

            await page.WaitForTimeoutAsync(pauseMs);

            // -------------------------------------------------
            // OTHER MARKETS (READY, BUT COMMENTED)
            // -------------------------------------------------

            // // MARCATORE DUO
            // var marcatoreDuoMacro = overlay
            //     .Locator("div.elemento-macro.pointer[data-id='a-2671']").First;
            // await marcatoreDuoMacro.ClickAsync(new() { Force = true });
            // await page.WaitForTimeoutAsync(800);
            // MergeGiocatore(result,
            //     await ExtractGiocatoriMarcatoreAsync(page, "marcatore_duo"));

            // // QUASI MARCATORE+
            // var quasiMarcatoreMacro = overlay
            //     .Locator("div.elemento-macro.pointer[data-id='a-3087']").First;
            // await quasiMarcatoreMacro.ClickAsync(new() { Force = true });
            // await page.WaitForTimeoutAsync(800);
            // MergeGiocatore(result,
            //     await ExtractGiocatoriMarcatoreAsync(page, "quasi_marcatore"));

            // // CARTELLINO
            // var cartellinoMacro = overlay
            //     .Locator("div.elemento-macro.pointer[data-id='a-2526']").First;
            // await cartellinoMacro.ClickAsync(new() { Force = true });
            // await page.WaitForTimeoutAsync(800);
            // MergeGiocatore(result,
            //     await ExtractGiocatoriMarcatoreAsync(page, "cartellino"));

            // -------------------------------------------------
            // Close overlay
            // -------------------------------------------------
            await CloseMatchOverlayAsync(page);
            return result;
        }

        // =========================================================
        // CLOSE OVERLAY (single source of truth)
        // =========================================================
        private static async Task CloseMatchOverlayAsync(IPage page)
        {
            var overlay = page.Locator("#xs-event-overlay-container").First;

            Console.WriteLine("❌ Closing match overlay");

            var closeBtn = overlay
                .Locator(".xs_eventOverlay__Header__title__closeButton")
                .First;

            await closeBtn.WaitForAsync(new()
            {
                Timeout = 5000,
                State = WaitForSelectorState.Visible
            });

            await closeBtn.ScrollIntoViewIfNeededAsync();
            await closeBtn.ClickAsync(new() { Force = true });

            await page.WaitForSelectorAsync(
                ".tabellaQuoteSquadre.pointer",
                new() { Timeout = 8000 }
            );

            Console.WriteLine("↩ Returned to league grid");
        }

        // =========================================================
        // EXTRACT GIOCATORI (GENERIC, MARKET-AWARE)
        // =========================================================
        private static async Task<
            Dictionary<string,
                Dictionary<string,
                    Dictionary<string,
                        Dictionary<string, string>>>>>
        ExtractGiocatoriMarcatoreAsync(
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

                // PLAYER (TEAM)
                var m = Regex.Match(title, @"^(.*?)\s+\((.*?)\)",
                    RegexOptions.IgnoreCase);
                if (!m.Success) continue;

                string player = m.Groups[1].Value.Trim();
                string team = m.Groups[2].Value.Trim();

                var cls = await header.GetAttributeAsync("class") ?? "";
                if (cls.Contains("collapsed", StringComparison.OrdinalIgnoreCase))
                {
                    await header.ScrollIntoViewIfNeededAsync();
                    await header.ClickAsync(new() { Force = true });
                    await page.WaitForTimeoutAsync(250);
                }

                var container = header.Locator(
                    "xpath=following-sibling::div[contains(@class,'tabella-quote-extra')]");

                if (!await container.IsVisibleAsync()) continue;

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

                        string label =
                            (await spans.Nth(0).InnerTextAsync()).Trim();
                        string odd =
                            (await spans.Nth(1).InnerTextAsync()).Trim();

                        result[marketKey][team][player][label] = odd;
                    }
                    catch { }
                }
            }

            return result;
        }

        // =========================================================
        // OPTIONAL MERGE HELPER (used by commented markets)
        // =========================================================
        private static void MergeGiocatore(
            Dictionary<string,
                Dictionary<string,
                    Dictionary<string,
                        Dictionary<string, string>>>> target,
            Dictionary<string,
                Dictionary<string,
                    Dictionary<string,
                        Dictionary<string, string>>>> source
        )
        {
            foreach (var market in source)
                target[market.Key] = market.Value;
        }
    }
}
