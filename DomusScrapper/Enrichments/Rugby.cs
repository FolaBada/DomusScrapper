
// using System;
// using System.Collections.Generic;
// using System.Linq;
// using System.Text.RegularExpressions;
// using System.Threading.Tasks;
// using Microsoft.Playwright;

// namespace DomusScrapper
// {
//     public static partial class DomusScraper
//     {
//            private static async Task EnrichRugbyOUAsync(
//     IPage page,
//     List<MatchData> matches)
// {
//     Console.WriteLine("[Rugby] Bulk O/U enrichment");

//     await EnsureMacroByAnyTextAsync(page, "Under/Over", "U/O", "Totale Punti");
//     await page.WaitForTimeoutAsync(300);

//     var rows = page.Locator(".tabellaQuoteSquadre");
//     int count = Math.Min(await rows.CountAsync(), matches.Count);

//     for (int i = 0; i < count; i++)
//     {
//         await EnrichRugbyOUAsync(
//             page,
//             rows.Nth(i),
//             matches[i].OUTotals
//         );
//     }
// }


//         // =========================
//         /* RUGBY: TT Handicap enrichment — EXACT clone of Ice Hockey logic */
//         // =========================
//         // ADD THIS NEW METHOD
//    private static async Task EnrichRugbyHandicapAsync(
//     IPage page,
//     List<MatchData> matches)
// {
//     Console.WriteLine("[Rugby] Bulk Handicap enrichment");

//     await EnsureMacroByAnyTextAsync(page, "Handicap", "T/T Handicap");
//     await page.WaitForTimeoutAsync(300);

//     var rows = page.Locator(".tabellaQuoteSquadre");
//     int count = Math.Min(await rows.CountAsync(), matches.Count);

//     for (int i = 0; i < count; i++)
//     {
//         await EnrichRugbyHandicapInRowAsync(
//             page,
//             rows.Nth(i),
//             matches[i].TTPlusHandicap
//         );
//     }
// }
//     }
// }
