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
        // AMERICAN FOOTBALL: collect O/U (inline selected + dropdown menu if present)
     private static async Task EnrichAmericanFootballOUAsync(
    IPage page,
    List<MatchData> matches)
{
    Console.WriteLine("[AF] Bulk O/U enrichment");

    // 1) FORCE MACRO ONCE
    await EnsureMacroByAnyTextAsync(page, "Under/Over", "U/O", "Totale Punti");
    await page.WaitForTimeoutAsync(300);

    // 2) LOOP ROWS
    var rows = page.Locator(".tabellaQuoteSquadre");
    int count = Math.Min(await rows.CountAsync(), matches.Count);

    for (int i = 0; i < count; i++)
    {
        await EnrichAmericanFootballOUInRowAsync(
            page,
            rows.Nth(i),
            matches[i].OUTotals
        );
    }
}
   // =========================
        // AMERICAN FOOTBALL: Handicap filter + dropdowns → parse 1/2 for all lines (ONLY AF touched)
        // =========================
    private static async Task EnrichAmericanFootballHandicapAsync(
    IPage page,
    List<MatchData> matches)
{
    Console.WriteLine("[AF] Bulk Handicap enrichment");

    // 1) FORCE MACRO ONCE
    await EnsureMacroByAnyTextAsync(page, "Handicap", "T/T Handicap", "Spread");
    await page.WaitForTimeoutAsync(300);

    // 2) LOOP ROWS
    var rows = page.Locator(".tabellaQuoteSquadre");
    int count = Math.Min(await rows.CountAsync(), matches.Count);

    for (int i = 0; i < count; i++)
    {
        await EnrichAmericanFootballHandicapInRowAsync(
            page,
            rows.Nth(i),
            matches[i].TTPlusHandicap
        );
    }
}


    }
}
