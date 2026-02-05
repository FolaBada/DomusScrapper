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
     private static async Task EnrichIceHockeyOUAsync(
    IPage page,
    List<MatchData> matches)
{
    Console.WriteLine("[Hockey] Bulk O/U enrichment");

    await EnsureMacroByAnyTextAsync(page, "Under/Over", "U/O", "Totale Gol");
    await page.WaitForTimeoutAsync(300);

    var rows = page.Locator(".tabellaQuoteSquadre");
    int count = Math.Min(await rows.CountAsync(), matches.Count);

    for (int i = 0; i < count; i++)
    {
        await EnrichIceHockeyOUInRowAsync(
            page,
            rows.Nth(i),
            matches[i].OUTotals
        );
    }
}



        // Find the O/U dropdown toggle inside a fixture row

        // Open the found toggle (with fallbacks) and ensure a dropdown-menu is shown near it
    private static async Task EnrichIceHockeyHandicapAsync(
    IPage page,
    List<MatchData> matches)
{
    Console.WriteLine("[Hockey] Bulk Handicap enrichment");

    await EnsureMacroByAnyTextAsync(page, "Handicap", "T/T Handicap");
    await page.WaitForTimeoutAsync(300);

    var rows = page.Locator(".tabellaQuoteSquadre");
    int count = Math.Min(await rows.CountAsync(), matches.Count);

    for (int i = 0; i < count; i++)
    {
        await EnrichIceHockeyHandicapInRowAsync(
            page,
            rows.Nth(i),
            matches[i].TTPlusHandicap
        );
    }
}


    }
}
