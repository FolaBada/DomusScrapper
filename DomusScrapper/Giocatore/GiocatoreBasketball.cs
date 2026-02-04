using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Playwright;

namespace DomusScrapper
{
    public static partial class DomusScraper
    {
        // =========================
        // Helpers
        // =========================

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

        // =========================
        // FORCE CLICK "Giocatori"
        // =========================
        // EXACT selector provided by you:
        // <div data-id="m-229" class="bordo-tondo elemento-macro pointer icona-selezionata agg-selezionata">Giocatori</div>

        private static async Task ForceClickBasketGiocatoriAsync(IPage page)
        {
            var giocatori = page.Locator("div[data-id='m-229']").First;

            // wait until it actually exists after match open
            await giocatori.WaitForAsync(new()
            {
                State = WaitForSelectorState.Visible,
                Timeout = 3000
            });

            await giocatori.ScrollIntoViewIfNeededAsync();
            await page.WaitForTimeoutAsync(150);

            // ALWAYS click. Do not trust pre-selected state.
            await giocatori.ClickAsync(new() { Force = true });
            await page.WaitForTimeoutAsync(300);

            Console.WriteLine("[BASKET][GIOCATORI] Clicked Giocatori macro");
        }

        // =========================
        // BASKETBALL GIOCATORI
        // =========================

        public static async Task ReadBasketGiocatoreAsync(
            IPage page,
            MatchData match
        )
        {
            // 1️⃣ FORCE Giocatori (this was missing before)
            await ForceClickBasketGiocatoriAsync(page);

            match.GiocatoreBasket ??=
                new Dictionary<string, Dictionary<string, Dictionary<string, string>>>(StringComparer.OrdinalIgnoreCase);

            // 2️⃣ Giocatori sub-markets (Punti, Rimbalzi, Assist, etc.)
            var marketButtons = page.Locator(
                "div.elemento-macro.pointer.filter:not([data-id='m-229'])"
            );

            int marketCount = await marketButtons.CountAsync();
            if (marketCount == 0)
            {
                Console.WriteLine($"[BASKET][GIOCATORI] No markets found for {match.Teams}");
                return;
            }

            for (int i = 0; i < marketCount; i++)
            {
                var marketBtn = marketButtons.Nth(i);
                if (!await marketBtn.IsVisibleAsync())
                    continue;

                string marketName = (await marketBtn.InnerTextAsync()).Trim();
                if (string.IsNullOrWhiteSpace(marketName))
                    continue;

                // 3️⃣ Click market (Punti / Rimbalzi / Assist / …)
                await marketBtn.ScrollIntoViewIfNeededAsync();
                await marketBtn.ClickAsync(new() { Force = true });
                await page.WaitForTimeoutAsync(300);

                if (!match.GiocatoreBasket.ContainsKey(marketName))
                {
                    match.GiocatoreBasket[marketName] =
                        new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
                }

                var teamBucket = match.GiocatoreBasket[marketName];

                if (!teamBucket.ContainsKey(match.Teams))
                {
                    teamBucket[match.Teams] =
                        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                }

                var outDict = teamBucket[match.Teams];

                // 4️⃣ Extract props
                var props = page.Locator("div.quota.quota-con-nome");
                int propCount = await props.CountAsync();

                for (int j = 0; j < propCount; j++)
                {
                    var prop = props.Nth(j);
                    var spans = prop.Locator("span");

                    if (await spans.CountAsync() < 2)
                        continue;

                    string label = (await spans.Nth(0).InnerTextAsync()).Trim();
                    string odd   = (await spans.Nth(1).InnerTextAsync()).Trim();

                    if (string.IsNullOrWhiteSpace(label) || string.IsNullOrWhiteSpace(odd))
                        continue;

                    outDict[label] = odd;
                }
            }

            Console.WriteLine($"🏀 Giocatori extracted → {match.Teams}");
        }
    }
}
