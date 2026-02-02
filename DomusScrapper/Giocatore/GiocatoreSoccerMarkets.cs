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

        private static async Task<bool> HandleMatchMode_GiocatoriAsync(
           IPage page,
           int pauseMs = 2000
       )

        {
            Console.WriteLine("🎯 Match mode detected");

            // The overlay container is ALWAYS in the DOM but often hidden
            var overlay = page.Locator("#xs-event-overlay-container").First;

            // =======================
            // 1️⃣ Wait for GIOCATORI (this is the REAL signal match mode is open)
            // =======================
            var giocatoriBtn = overlay.Locator("div.elemento-macro.pointer[data-id='m-244']").First;

            bool hasGiocatori = false;
            try
            {
                await giocatoriBtn.WaitForAsync(new()
                {
                    Timeout = 3000,
                    State = WaitForSelectorState.Visible
                });
                hasGiocatori = true;
            }
            catch
            {
                Console.WriteLine("⏭ No Giocatori market for this match, skipping");
            }
       if (!hasGiocatori)
{
    Console.WriteLine("⏭ No Giocatori market for this match, skipping");

    await CloseMatchOverlayAsync(page);

    return false;
}


            Console.WriteLine("➡ Clicking Giocatori");
            await giocatoriBtn.ScrollIntoViewIfNeededAsync();
            await giocatoriBtn.ClickAsync(new() { Force = true });

            // wait for Giocatori markets to render
            await page.WaitForTimeoutAsync(800);

            // =======================
            // Click MARCATORE macro
            // =======================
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

            // allow Marcatore odds to load
            await page.WaitForTimeoutAsync(800);

            // =======================
            // Extract MARCATORE odds
            // =======================
            await ExtractGiocatoriMarcatoreAsync(page);

            // ⏸ intentional pause AFTER extraction
            await page.WaitForTimeoutAsync(pauseMs);


            // =======================
            // Click MARCATORE DUO
            // =======================
            // Console.WriteLine("➡ Selecting Marcatore Duo market");

            // var marcatoreDuoMacro = overlay
            //     .Locator("div.elemento-macro.pointer[data-id='a-2671']")
            //     .First;

            // await marcatoreDuoMacro.WaitForAsync(new()
            // {
            //     Timeout = 6000,
            //     State = WaitForSelectorState.Visible
            // });

            // await marcatoreDuoMacro.ScrollIntoViewIfNeededAsync();
            // await marcatoreDuoMacro.ClickAsync(new() { Force = true });

            // // allow Marcatore Duo odds to load
            // await page.WaitForTimeoutAsync(800);

            // // =======================
            // // Extract MARCATORE DUO odds
            // // =======================
            // Console.WriteLine("⚽ [GIOCATORI] Extracting Marcatore Duo markets");
            // await ExtractGiocatoriMarcatoreAsync(page);

            // // ⏸ intentional pause after extraction
            // await page.WaitForTimeoutAsync(pauseMs);

            // // =======================
            // // Click QUASI MARCATORE+
            // // =======================
            // Console.WriteLine("➡ Selecting Quasi Marcatore+ market");

            // var quasiMarcatoreMacro = overlay
            //     .Locator("div.elemento-macro.pointer[data-id='a-3087']")
            //     .First;

            // await quasiMarcatoreMacro.WaitForAsync(new()
            // {
            //     Timeout = 6000,
            //     State = WaitForSelectorState.Visible
            // });

            // await quasiMarcatoreMacro.ScrollIntoViewIfNeededAsync();
            // await quasiMarcatoreMacro.ClickAsync(new() { Force = true });

            // // allow odds to load
            // await page.WaitForTimeoutAsync(800);

            // // =======================
            // // Extract QUASI MARCATORE+ odds
            // // =======================
            // Console.WriteLine("⚽ [GIOCATORI] Extracting Quasi Marcatore+ markets");
            // await ExtractGiocatoriMarcatoreAsync(page);

            // // ⏸ pause
            // await page.WaitForTimeoutAsync(pauseMs);


            // // =======================
            // // Click CARTELLINO
            // // =======================
            // Console.WriteLine("➡ Selecting Cartellino market");

            // var cartellinoMacro = overlay
            //     .Locator("div.elemento-macro.pointer[data-id='a-2526']")
            //     .First;

            // await cartellinoMacro.WaitForAsync(new()
            // {
            //     Timeout = 6000,
            //     State = WaitForSelectorState.Visible
            // });

            // await cartellinoMacro.ScrollIntoViewIfNeededAsync();
            // await cartellinoMacro.ClickAsync(new() { Force = true });

            // // allow odds to load
            // await page.WaitForTimeoutAsync(800);

            // // =======================
            // // Extract CARTELLINO odds
            // // =======================
            // Console.WriteLine("⚽ [GIOCATORI] Extracting Cartellino markets");
            // await ExtractGiocatoriMarcatoreAsync(page);

            // // ⏸ pause
            // await page.WaitForTimeoutAsync(pauseMs);


            // =======================
            // 2️⃣ Close match overlay (REAL close button)
            // =======================
          await CloseMatchOverlayAsync(page);
return true;

        }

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

    // Wait until grid is back
    await page.WaitForSelectorAsync(
        ".tabellaQuoteSquadre.pointer",
        new() { Timeout = 8000 }
    );

    Console.WriteLine("↩ Returned to league grid");
}


        private static async Task ExtractGiocatoriMarcatoreAsync(IPage page)
        {
            Console.WriteLine("⚽ [GIOCATORI] Extracting Marcatore markets");

            var accordions = page.Locator("div.titolo-giocate-extra[role='button']");
            int count = await accordions.CountAsync();

            Console.WriteLine($"⚽ [GIOCATORI] Found {count} player entries");

            for (int i = 0; i < count; i++)
            {
                var header = accordions.Nth(i);

                string title = "";
                try
                {
                    title = (await header.InnerTextAsync()).Trim();
                }
                catch { }

                // Check collapsed state
                var cls = await header.GetAttributeAsync("class") ?? "";
                bool isCollapsed = cls.Contains("collapsed", StringComparison.OrdinalIgnoreCase);

                if (isCollapsed)
                {
                    Console.WriteLine($"➡ Opening accordion: {title}");
                    await header.ScrollIntoViewIfNeededAsync();
                    await header.ClickAsync(new() { Force = true });
                    await page.WaitForTimeoutAsync(300);
                }
                else
                {
                    Console.WriteLine($"ℹ Already open: {title}");
                }

                // The content is the immediate sibling .tabella-quote-extra
                var container = header.Locator("xpath=following-sibling::div[contains(@class,'tabella-quote-extra')]");

                if (!await container.IsVisibleAsync())
                {
                    Console.WriteLine($"⚠ No visible odds container for {title}");
                    continue;
                }

                var quotes = container.Locator("div.quota");
                int qCount = await quotes.CountAsync();

                for (int q = 0; q < qCount; q++)
                {
                    try
                    {
                        var row = quotes.Nth(q);
                        var spans = row.Locator("span");

                        if (await spans.CountAsync() < 2)
                            continue;

                        string label = (await spans.Nth(0).InnerTextAsync()).Trim();
                        string odd = (await spans.Nth(1).InnerTextAsync()).Trim();

                        Console.WriteLine($"📊 [GIOCATORI][MARCATORE] {title} → {label} = {odd}");
                    }
                    catch { }
                }
            }
        }

    }
}