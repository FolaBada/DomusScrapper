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
        // ============================================================
        // ✅ BASKETBALL MATCH MODE → GIOCATORI EXTRACTION (EUROBET SHAPE)
        // Output:
        //
        // "Punti": {
        //   "Lakers vs Celtics": {
        //     "LeBron - 25.5": { "O": "1.85", "U": "1.90" }
        //   }
        // }
        // ============================================================

    private static async Task<
    Dictionary<string,
        Dictionary<string,
            Dictionary<string,
                Dictionary<string, string>>>?>>
HandleMatchMode_GiocatoriBasketAsync(
    IPage page,
    string teamsKey,
    int pauseMs = 2000
)
{
    Console.WriteLine("🏀 [BASKET][MODAL] Opening Giocatori...");

    var overlay = page.Locator("#xs-event-overlay-container").First;

 // ✅ 1️⃣ Click Giocatori macro (Basket = m-229)
var giocatoriBtn = overlay.Locator("div[data-id='m-229']").First;

// ✅ IMPORTANT: Giocatori is NOT always available
if (await giocatoriBtn.CountAsync() == 0 ||
    !await giocatoriBtn.IsVisibleAsync(new() { Timeout = 1500 }))
{
    Console.WriteLine("⚠ [BASKET][MODAL] No Giocatori macro for this match. Skipping fixture.");

    await SafeCloseOverlayAsync(page);
    return null; // ← skip this match cleanly
}

// ✅ Only click if it exists
await giocatoriBtn.ScrollIntoViewIfNeededAsync();
await giocatoriBtn.ClickAsync(new() { Force = true });
await page.WaitForTimeoutAsync(600);


    // ✅ Result structure:
    // Market -> TeamsKey -> Player-Line -> {O,U}
    var result =
        new Dictionary<string,
            Dictionary<string,
                Dictionary<string,
                    Dictionary<string, string>>>>(
            StringComparer.OrdinalIgnoreCase);

    // ✅ 2️⃣ Markets Domus provides
    await TryBasketMarketAsync(page, overlay, result, "Punti", "a-2233", teamsKey);
    // await TryBasketMarketAsync(page, overlay, result, "Rimbalzi", "a-2235", teamsKey);
    // await TryBasketMarketAsync(page, overlay, result, "Assist", "a-2234", teamsKey);

    await page.WaitForTimeoutAsync(pauseMs);

    await SafeCloseOverlayAsync(page);

    return result;
}


private static async Task TryBasketMarketAsync(
    IPage page,
    ILocator overlay,
    Dictionary<string,
        Dictionary<string,
            Dictionary<string,
                Dictionary<string, string>>>> target,
    string marketName,
    string dataId,
    string teamsKey
)
{
    Console.WriteLine($"➡ Clicking Basket market {marketName}");

    var macro = overlay.Locator($"div[data-id='{dataId}']").First;

    if (!await macro.IsVisibleAsync())
    {
        Console.WriteLine($"↪ Market {marketName} not found");
        return;
    }

    await macro.ScrollIntoViewIfNeededAsync();
    await macro.ClickAsync(new() { Force = true });
    await page.WaitForTimeoutAsync(600);

    // ✅ Extract accordion rows (same as soccer)
    var extracted = await ExtractBasketAccordionAsync(page, teamsKey);

    if (extracted.Count > 0)
    {
        target[marketName] = extracted;
        Console.WriteLine($"✅ {marketName} extracted COUNT={extracted.Count}");
    }
}
private static async Task<
    Dictionary<string,
        Dictionary<string,
            Dictionary<string, string>>>>
ExtractBasketAccordionAsync(
    IPage page,
    string teamsKey
)
{
    var result =
        new Dictionary<string,
            Dictionary<string,
                Dictionary<string, string>>>(
            StringComparer.OrdinalIgnoreCase);

    result[teamsKey] =
        new Dictionary<string,
            Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

    // Accordion headers
    var accordions =
        page.Locator("div.titolo-giocate-extra[role='button']");

    int count = await accordions.CountAsync();
    Console.WriteLine($"🏀 Found {count} prop rows");

    for (int i = 0; i < count; i++)
    {
        var header = accordions.Nth(i);

        string title = (await header.InnerTextAsync()).Trim();

        // Example:
        // U/O 3.5 PUNTI HARRISON BARNES INCL. T.S
        if (!title.Contains("U/O"))
            continue;

        // Expand if collapsed
        var cls = await header.GetAttributeAsync("class") ?? "";
        if (cls.Contains("collapsed"))
        {
            await header.ClickAsync(new() { Force = true });
            await page.WaitForTimeoutAsync(200);
        }

        // Find quote container
        var container = header.Locator(
            "xpath=following-sibling::div[contains(@class,'tabella-quote-extra')]"
        );

        if (!await container.IsVisibleAsync())
            continue;

        var quotes = container.Locator("div.quota");
        int qCount = await quotes.CountAsync();

        for (int q = 0; q < qCount; q++)
        {
            var spans = quotes.Nth(q).Locator("span");
            if (await spans.CountAsync() < 2)
                continue;

            string label = (await spans.Nth(0).InnerTextAsync()).Trim();
            string odd = (await spans.Nth(1).InnerTextAsync()).Trim();

            // OVER (PLAYER/3.5)
            var m = Regex.Match(label,
                @"^(OVER|UNDER)\s*\((.+?)\/([\d.,]+)\)",
                RegexOptions.IgnoreCase);

            if (!m.Success) continue;

            string side = m.Groups[1].Value.ToUpperInvariant();
            string player = m.Groups[2].Value.Trim();
            string line = m.Groups[3].Value.Trim();

          string playerKey = $"{player} - {line}";
string ouKey = (side == "OVER") ? "O" : "U";

if (!result[teamsKey].ContainsKey(playerKey))
    result[teamsKey][playerKey] =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

// ✅ STORE odd
result[teamsKey][playerKey][ouKey] = odd;

// ✅ LOG immediately so you SEE it being grabbed
Console.WriteLine(
    $"🎯 [BASKET][PROP] {teamsKey} | {playerKey} | {ouKey} = {odd}"
);

        }
    }

    return result;
}

        // ============================================================
        // ✅ Basket Giocatori macro clicker (NOT Soccer selector)
        // ============================================================
        private static async Task ClickBasketGiocatoriMacroAsync(IPage page)
        {
            var macro =
                page.Locator("div.elemento-macro.pointer[data-id='m-229']")
                    .First;

            try
            {
                await macro.WaitForAsync(new()
                {
                    Timeout = 4000,
                    State = WaitForSelectorState.Visible
                });
            }
            catch
            {
                Console.WriteLine("⚠ [BASKET][MODAL] Giocatori macro not found");
                return;
            }

            Console.WriteLine("➡ Clicking Basket Giocatori macro");

            await macro.ScrollIntoViewIfNeededAsync();
            await macro.ClickAsync(new() { Force = true });

            await page.WaitForTimeoutAsync(500);
        }
    }
}
