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
        // MATCH MODE – SOCCER GIOCATORI (UNCHANGED)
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
            await giocatoriBtn.ScrollIntoViewIfNeededAsync();
            await giocatoriBtn.ClickAsync(new() { Force = true });
            await page.WaitForTimeoutAsync(600);

            var result =
                new Dictionary<string,
                    Dictionary<string,
                        Dictionary<string,
                            Dictionary<string, string>>>>(
                    StringComparer.OrdinalIgnoreCase);

            await TryMarketAsync(page, overlay, result, "marcatore", "a-2544");

            await page.WaitForTimeoutAsync(pauseMs);

            await SafeCloseOverlayAsync(page);

            return result.Count == 0 ? null : result;
        }

        // =========================================================
        // SOCCER MARKET HANDLER (UNCHANGED)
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
        // ✅ BASKET MARKET HANDLER (FIXED TYPES)
        // target shape is:
        // marketKey -> teamsKey -> playerLine -> { "O": odd, "U": odd }
        // =========================================================
  private static async Task TryMarketBasketAsync(
    IPage page,
    ILocator overlay,
    Dictionary<string,
        Dictionary<string,
            Dictionary<string,
                Dictionary<string, string>>>> target,
    string marketKey,
    string dataId,
    string teamsKey
)
{
    Console.WriteLine($"\n===============================");
    Console.WriteLine($"🏀 [BASKET] MARKET START: {marketKey}");
    Console.WriteLine($"TeamsKey = {teamsKey}");
    Console.WriteLine($"===============================\n");

    var macro = overlay
        .Locator($"div.elemento-macro.pointer[data-id='{dataId}']")
        .First;

    if (!await macro.IsVisibleAsync(new() { Timeout = 2000 }))
    {
        Console.WriteLine($"❌ Market button NOT visible: {marketKey}");
        return;
    }

    Console.WriteLine($"➡ Clicking market macro {marketKey} ({dataId})");
    await macro.ScrollIntoViewIfNeededAsync();
    await macro.ClickAsync(new() { Force = true });

    // Wait for odds rows
    try
    {
        await page.WaitForSelectorAsync(
            "div.quote-extra-partita div.quota span",
            new() { Timeout = 8000 }
        );
    }
    catch
    {
        Console.WriteLine($"❌ Rows never appeared for {marketKey}");
        return;
    }

    Console.WriteLine($"✅ Rows appeared for {marketKey}, extracting...");

    var extracted = await ExtractGiocatoriBasketAsync(page, teamsKey);

    if (!extracted.TryGetValue(teamsKey, out var players))
    {
        Console.WriteLine($"❌ Extracted dict missing teamsKey bucket!");
        return;
    }

    Console.WriteLine($"📌 Extracted {players.Count} playerLines for {marketKey}");

    if (players.Count == 0)
    {
        Console.WriteLine($"⚠ Market {marketKey} empty after extraction");
        return;
    }

    // Attach into final shape
    target[marketKey] =
        new Dictionary<string,
            Dictionary<string,
                Dictionary<string, string>>>(StringComparer.OrdinalIgnoreCase);

    target[marketKey][teamsKey] =
        new Dictionary<string,
            Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

    foreach (var kv in players)
    {
        target[marketKey][teamsKey][kv.Key] = kv.Value;
    }

    Console.WriteLine($"✅ Market {marketKey} stored into target JSON shape");
    Console.WriteLine($"===============================\n");
}

        // =========================================================
        // ✅ BASKET EXTRACTION (FIXED + LAZY LOAD SCROLL)
        //
        // Returns:
        // teamsKey -> playerLine -> { "O": odd, "U": odd }
        //
        // Key fix for "only a few odds":
        // Domus virtualizes/loads more odds only when you scroll.
        // =========================================================
       
    private static async Task<
    Dictionary<string,
        Dictionary<string,
            Dictionary<string, string>>>>
ExtractGiocatoriBasketAsync(
    IPage page,
    string teamsKey
)
{
    Console.WriteLine($"\n🟢 [BASKET][EXTRACT] START Extraction for {teamsKey}");

    var result =
        new Dictionary<string,
            Dictionary<string,
                Dictionary<string, string>>>(StringComparer.OrdinalIgnoreCase);

    result[teamsKey] =
        new Dictionary<string,
            Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

    var overlay = page.Locator("#xs-event-overlay-container").First;

    int stableRounds = 0;
    int lastSeenCount = 0;

    for (int round = 0; round < 80; round++)
    {
        var quotas = page.Locator("div.quote-extra-partita div.quota");
        int qCount = await quotas.CountAsync();

        Console.WriteLine($"🔄 Round {round + 1}: DOM quotas visible = {qCount}");

        for (int i = 0; i < qCount; i++)
        {
            try
            {
                var spans = quotas.Nth(i).Locator("span");
                if (await spans.CountAsync() < 2) continue;

                string label = (await spans.Nth(0).InnerTextAsync()).Trim();
                string odd   = (await spans.Nth(1).InnerTextAsync()).Trim();

                if (string.IsNullOrWhiteSpace(label) ||
                    string.IsNullOrWhiteSpace(odd))
                    continue;

                var m = Regex.Match(label,
                    @"^(OVER|UNDER)\s*\((.+?)\/([\d.,]+)\)",
                    RegexOptions.IgnoreCase);

                if (!m.Success) continue;

                string side   = m.Groups[1].Value.ToUpperInvariant();
                string player = m.Groups[2].Value.Trim();
                string line   = m.Groups[3].Value.Trim().Replace(",", ".");

                string playerLineKey = $"{player} - {line}";
                string ouKey = (side == "OVER") ? "O" : "U";

                if (!result[teamsKey].TryGetValue(playerLineKey, out var ouMap))
                {
                    ouMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    result[teamsKey][playerLineKey] = ouMap;

                    Console.WriteLine($"➕ NEW PLAYERLINE: {playerLineKey}");
                }

                ouMap[ouKey] = odd;

                Console.WriteLine($"   ↪ {playerLineKey} [{ouKey}] = {odd}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"⚠ Extraction error row {i}: {ex.Message}");
            }
        }

        int currentKeys = result[teamsKey].Count;
        Console.WriteLine($"📌 Total unique playerLines so far: {currentKeys}");

        // Stop condition
        if (qCount <= lastSeenCount)
            stableRounds++;
        else
            stableRounds = 0;

        lastSeenCount = qCount;

        if (stableRounds >= 8)
        {
            Console.WriteLine("⛔ No DOM growth detected, stopping scroll.");
            break;
        }

        // Scroll down
        Console.WriteLine("⬇ Scrolling overlay to load more rows...");
        try
        {
            var handle = await overlay.ElementHandleAsync();
            if (handle != null)
            {
                await page.EvaluateAsync(@"(el) => {
                    el.scrollTop = el.scrollTop + el.clientHeight;
                }", handle);
            }
        }
        catch
        {
            Console.WriteLine("⚠ Scroll failed, using PageDown fallback");
            try { await page.Keyboard.PressAsync("PageDown"); } catch { }
        }

        await page.WaitForTimeoutAsync(250);
    }

    Console.WriteLine($"\n✅ [BASKET][EXTRACT] DONE → Total playerLines={result[teamsKey].Count}");
    Console.WriteLine("=====================================\n");

    return result;
}

        // =========================================================
        // SOCCER GENERIC EXTRACTION (UNCHANGED)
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

                var m = Regex.Match(title, @"^(.*?)\s+\((.*?)\)");
                if (!m.Success) continue;

                string player = m.Groups[1].Value.Trim();
                string team = m.Groups[2].Value.Trim();

                var cls = await header.GetAttributeAsync("class") ?? "";
                if (cls.Contains("collapsed"))
                {
                    await header.ClickAsync(new() { Force = true });
                    await page.WaitForTimeoutAsync(200);
                }

                var container = header.Locator(
                    "xpath=following-sibling::div[contains(@class,'tabella-quote-extra')]");

                if (!await container.IsVisibleAsync()) continue;

                if (!result[marketKey].ContainsKey(team))
                    result[marketKey][team] = new(StringComparer.OrdinalIgnoreCase);

                if (!result[marketKey][team].ContainsKey(player))
                    result[marketKey][team][player] = new(StringComparer.OrdinalIgnoreCase);

                var quotes = container.Locator("div.quota");
                int qCount = await quotes.CountAsync();

                for (int q = 0; q < qCount; q++)
                {
                    var spans = quotes.Nth(q).Locator("span");
                    if (await spans.CountAsync() < 2) continue;

                    string label = (await spans.Nth(0).InnerTextAsync()).Trim();
                    string odd = (await spans.Nth(1).InnerTextAsync()).Trim();

                    result[marketKey][team][player][label] = odd;
                }
            }

            return result;
        }

        // =========================================================
        // CanonTeamsKey (so your other file compiles)
        // =========================================================
        private static string CanonTeamsKey(string s)
        {
            if (string.IsNullOrWhiteSpace(s))
                return "";

            s = s.Replace('\u00A0', ' ').Trim();
            s = Regex.Replace(s, @"\s+", " ");
            return s.ToLowerInvariant();
        }

        // =========================================================
        // SAFE OVERLAY CLOSE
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
                    await closeBtn.ClickAsync(new() { Force = true });
                else
                    await page.Keyboard.PressAsync("Escape");
            }
            catch
            {
                try { await page.Keyboard.PressAsync("Escape"); } catch { }
            }

            await page.WaitForTimeoutAsync(600);
        }
    }
}
