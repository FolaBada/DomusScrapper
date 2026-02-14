using System.Collections.Generic;
using System.Linq;
using Microsoft.Playwright;
using System.Text.Json;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json.Serialization;
using System.Net;
using System.Net.Http;
using System.Text.Encodings.Web; // for JavaScriptEncoder.UnsafeRelaxedJsonEscaping



namespace DomusScrapper
{
    public static partial class DomusScraper
    {
        // === DB POSTING (mirror Eurobet) ===

        public static async Task RunAsync(string? startSport = null)
        {
            Console.WriteLine("Launching browser...");

            var playwright = await Playwright.CreateAsync();
            var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
            {
                Headless = false,
                SlowMo = 1000,
                Devtools = false
            });

            var context = await browser.NewContextAsync();
            var page = await context.NewPageAsync();

            Console.WriteLine("Navigating to Domusbet...");
            await page.GotoAsync("https://www.domusbet.it/scommesse-sportive", new()
            {
                WaitUntil = WaitUntilState.Load,
                Timeout = 60000
            });

            // Force remove cookie popup immediately (prevention)
            await page.EvaluateAsync(@"() => {
        const popup = document.querySelector('#CybotCookiebotDialog');
        if (popup) popup.remove();
    }");

            await HandleCookiebot(page);
            await HandleRandomPopup(page);

            // Ensure sports section is loaded
            await page.WaitForSelectorAsync(".card.elemento-competizioni-widget .titolo-accordion a", new() { Timeout = 15000 });

            var sports = await GetSports(page);

            // ======== NEW: honor startSport if provided (minimal, non-invasive) ========
            if (!string.IsNullOrWhiteSpace(startSport))
            {
                string wanted = startSport.Trim();

                if (wanted.Equals("Soccer", StringComparison.OrdinalIgnoreCase) ||
                    wanted.Equals("Football", StringComparison.OrdinalIgnoreCase))
                    wanted = "Calcio";
                else if (wanted.Equals("American Football", StringComparison.OrdinalIgnoreCase) ||
                         wanted.Equals("NFL", StringComparison.OrdinalIgnoreCase) ||
                         wanted.Equals("Football Americano", StringComparison.OrdinalIgnoreCase))
                    wanted = "Football Americano";
                else if (wanted.Equals("Basketball", StringComparison.OrdinalIgnoreCase))
                    wanted = "Pallacanestro";
                else if (wanted.Equals("Ice Hockey", StringComparison.OrdinalIgnoreCase) ||
                         wanted.Equals("Ice-Hockey", StringComparison.OrdinalIgnoreCase) ||
                         wanted.Equals("Hockey", StringComparison.OrdinalIgnoreCase))
                    wanted = "Hockey su ghiaccio";
                else if (wanted.Equals("Baseball", StringComparison.OrdinalIgnoreCase))
                    wanted = "Baseball";



                // try exact (case-insensitive)
                var filtered = sports.Where(s => s.Equals(wanted, StringComparison.OrdinalIgnoreCase)).ToList();

                // small fallback: allow matching "Basket" vs "Pallacanestro"
                if (filtered.Count == 0 && wanted.Equals("Pallacanestro", StringComparison.OrdinalIgnoreCase))
                    filtered = sports.Where(s => s.Equals("Basket", StringComparison.OrdinalIgnoreCase) ||
                                                 s.Equals("Pallacanestro", StringComparison.OrdinalIgnoreCase)).ToList();

                // if still none, soft contains as last resort
                if (filtered.Count == 0)
                    filtered = sports.Where(s => s.IndexOf(wanted, StringComparison.OrdinalIgnoreCase) >= 0).ToList();

                if (filtered.Count == 0)
                {
                    Console.WriteLine($"⚠ Requested sport '{startSport}' not found in sidebar. Available: {string.Join(", ", sports)}");
                    return;
                }

                sports = filtered;
            }
            // ======== END NEW ========

            if (sports.Count == 0)
            {
                Console.WriteLine("⚠ No sports detected. Taking screenshot for debugging...");
                await page.ScreenshotAsync(new PageScreenshotOptions { Path = "no_sports.png" });
                return;
            }

            foreach (var sport in sports)
            {
                Console.WriteLine($"\n=== Processing sport: {sport} ===");

                await ClickSportSection(page, sport);
                // Focus navigation on American Football only


                await HandleRandomPopup(page);

                var leagues = await GetLeagueLabelsForSport(page);

                // 🔽 START FROM SERIE A
                // if (sport.Equals("Calcio", StringComparison.OrdinalIgnoreCase))
                // {
                //     var idx = leagues.FindIndex(l =>
                //         l.Equals("Italia - Serie A", StringComparison.OrdinalIgnoreCase) ||
                //         l.Equals("Serie A", StringComparison.OrdinalIgnoreCase));

                //     if (idx >= 0)
                //     {
                //         leagues = leagues.Skip(idx).ToList();
                //         Console.WriteLine($"⚽ Starting from league: {leagues.First()}");
                //     }
                //     else
                //     {
                //         Console.WriteLine("⚠ Serie A not found, processing all leagues");
                //     }
                // }

                foreach (var league in leagues)
                {
                    Console.WriteLine($"\n--- Processing league: {league} ---");

                    await HandleRandomPopup(page);

                    // 🔴 MARATHON-STYLE RESET (ONLY ADDITION)
                    await UncheckAllLeagues_Domusbet(page);

                    // ✅ click ONE league, not accumulated
                    await ClickLeagueAndLoadOdds(page, league);
                    var matches = await ExtractOddsAsync(page);

                    if (sport.Equals("Calcio", StringComparison.OrdinalIgnoreCase))
                    {
                        Console.WriteLine("[OU][SOCCER] Forcing Under/Over macro...");
                        var ok = await EnsureOUMacroStrictAsync(page);
                        Console.WriteLine($"[OU][SOCCER] Under/Over macro selected = {ok}");
                    }

                    // ===== Marathon-style enrichment (BULK, not per-row) =====
                    if (sport.Equals("Football Americano", StringComparison.OrdinalIgnoreCase))
                    {
                        await EnrichAmericanFootballHandicapAsync(page, matches);
                        await EnrichAmericanFootballOUAsync(page, matches);
                    }
                    else if (sport.Contains("Hockey", StringComparison.OrdinalIgnoreCase))
                    {
                        await EnrichIceHockeyOUAsync(page, matches);
                        await EnrichIceHockeyHandicapAsync(page, matches);
                    }
                    else if (sport.Equals("Rugby", StringComparison.OrdinalIgnoreCase))
                    {
                        Console.WriteLine("[RUGBY] Extracting INLINE O/U + Handicap");

                        // 1️⃣ UNDER / OVER (INLINE)
                        await EnsureRugbyUnderOverViewAsync(page);
                        foreach (var m in matches)
                        {
                            if (m.Row == null) continue;
                            await EnrichRugbyInlineOUAsync(page, m);
                        }

                        // 2️⃣ HANDICAP (INLINE)
                        await EnsureRugbyHandicapViewAsync(page);
                        foreach (var m in matches)
                        {
                            if (m.Row == null) continue;
                            await EnrichRugbyInlineHandicapAsync(page, m);
                        }
                    }

                    else if (sport.Equals("Pallacanestro", StringComparison.OrdinalIgnoreCase)
                       || sport.Equals("Basket", StringComparison.OrdinalIgnoreCase))
                    {
                        Console.WriteLine("[BASKET] Extracting O/U + Handicap per row");

                        await page.WaitForTimeoutAsync(300);

                        foreach (var m in matches)
                        {
                            if (m.Row == null) continue;
                            await ReadBasketOUAndHandicapSequentialAsync(page, m);
                        }
                    }

                    else if (sport.Equals("Tennis", StringComparison.OrdinalIgnoreCase))
                    {
                        Console.WriteLine("[TENNIS] Extracting O/U + Handicap per row");

                        await page.WaitForTimeoutAsync(300);

                        foreach (var m in matches)
                        {
                            if (m.Row == null) continue;
                            await ReadTennisOUAndHandicapSequentialAsync(page, m);
                        }
                    }





                    // soccer handled separately (OU + giocatori)


                    // ⚽ soccer only
                    if (sport.Equals("Calcio", StringComparison.OrdinalIgnoreCase))
                    {
                        var giocatoriByMatch = await CollectGiocatoriCalcioByMatchAsync(page);

                        foreach (var m in matches)
                        {
                            var key = CanonTeamsKey(m.Teams);

                            if (giocatoriByMatch.TryGetValue(key, out var markets))
                            {
                                m.GiocatoreCalcio = markets;

                                Console.WriteLine(
                                    $"[DEBUG][BULK] {m.Teams} GiocatoreCalcio = COUNT={markets.Count}"
                                );
                            }
                            else
                            {
                                Console.WriteLine(
                                    $"[DEBUG][BULK] {m.Teams} GiocatoreCalcio = NOT FOUND"
                                );
                            }



                            // ✅ NEW: O/U 2.5 only (Marathon-style)
                            var rows = page.Locator(".tabellaQuoteSquadre")
                                     .Filter(new() { HasTextString = m.Teams.Split(" vs ")[0] });

                            var rowCount = await rows.CountAsync();
                            Console.WriteLine($"[OU][SOCCER] Match '{m.Teams}' row candidates = {rowCount}");

                            if (rowCount == 0)
                            {
                                Console.WriteLine($"[OU][SOCCER][WARN] No row found for '{m.Teams}'");
                                continue;
                            }

                            await EnrichSoccerOU25Async(page, rows.First, m.OUTotals);

                        }
                    }

                    if (sport.Equals("Calcio", StringComparison.OrdinalIgnoreCase))
                    {
                        Console.WriteLine("🚪 Starting per-match modal phase");

                        // Take a snapshot count ONCE
                        var teamRows = page.Locator(".tabellaQuoteSquadre.pointer");
                        int total = await teamRows.CountAsync();

                        Console.WriteLine($"🎯 Found {total} matches");

                        for (int i = 0; i < total; i++)
                        {
                            // Re-query every iteration to avoid stale handles
                            teamRows = page.Locator(".tabellaQuoteSquadre.pointer");

                            if (i >= await teamRows.CountAsync())
                                break;

                            var row = teamRows.Nth(i);

                            Console.WriteLine($"➡ Opening match {i + 1}/{total}");
                            await row.ScrollIntoViewIfNeededAsync();
                            await page.WaitForTimeoutAsync(300);

                            // 🚨 LIVE MATCH DETECTION — skip ONLY this fixture
                            if (await row.Locator("svg.xs_jersey").CountAsync() > 0)
                            {
                                Console.WriteLine($"⏭ Live match detected, skipping match {i + 1}/{total}");
                                continue; // ← IMPORTANT: skips only THIS row
                            }

                            await row.ClickAsync(new() { Force = true });

                            var giocatori = await HandleMatchMode_GiocatoriAsync(page, pauseMs: 2000);

                            if (giocatori == null || giocatori.Count == 0)
                            {
                                Console.WriteLine("↪ Modal Giocatori empty or missing, keeping existing data");
                                continue; // ← DO NOT discard the match
                            }


                            // find MatchData corresponding to this row
                            // Extract teams from the clicked row
                            string? teamsKey = null;
                            try
                            {
                                var bolds = await row.Locator("p.font-weight-bold").AllInnerTextsAsync();
                                var t = bolds
                                    .Select(x => x?.Replace('\u00A0', ' ').Trim())
                                    .Where(x => !string.IsNullOrWhiteSpace(x) && !x.Equals("vs", StringComparison.OrdinalIgnoreCase))
                                    .Take(2)
                                    .ToList();

                                if (t.Count == 2)
                                    teamsKey = $"{t[0]} vs {t[1]}";
                            }
                            catch { }

                            if (teamsKey == null)
                            {
                                Console.WriteLine("⚠ Could not resolve teams from match row");
                            }
                            else
                            {
                                var matchData = matches.FirstOrDefault(m =>
                                CanonTeamsKey(m.Teams) == CanonTeamsKey(teamsKey));

                                if (matchData == null)
                                {
                                    Console.WriteLine($"⚠ No MatchData found for {teamsKey}");
                                }
                                else
                                {
                                    if (giocatori != null && giocatori.Count > 0)
                                    {
                                        matchData.GiocatoreCalcio = giocatori;
                                        Console.WriteLine($"✅ Giocatori attached from MODAL → {teamsKey} (COUNT={giocatori.Count})");
                                    }
                                    else
                                    {
                                        Console.WriteLine($"↪ Modal Giocatori empty, keeping BULK → {teamsKey}");
                                    }

                                    Console.WriteLine($"✅ Giocatori attached to {teamsKey}");
                                }
                            }




                            // Small settle before next iteration
                            await page.WaitForTimeoutAsync(400);
                        }

                        Console.WriteLine("✅ All matches processed");
                        foreach (var m in matches)
                        {
                            if (sport.Equals("Calcio", StringComparison.OrdinalIgnoreCase))
                            {
                                Console.WriteLine(
                                    $"[DEBUG][PRE-TRANSFORM] {m.Teams} GiocatoreCalcio = " +
                                    (m.GiocatoreCalcio == null ? "NULL" : $"COUNT={m.GiocatoreCalcio.Count}")
                                );
                            }
                        }


                        await TransformAndExportAsync(
                            $"{sport}_{league.Replace(" ", "_")}.json",
                            matches,
                            sport,
                            league
                        );



                        // Navigate back for next league
                        await page.GotoAsync("https://www.domusbet.it/scommesse-sportive", new()
                        {
                            WaitUntil = WaitUntilState.Load,
                            Timeout = 60000
                        });

                        // Re-handle popups after navigation
                        await page.EvaluateAsync(@"() => {
                const popup = document.querySelector('#CybotCookiebotDialog');
                if (popup) popup.remove();
            }");

                        await HandleCookiebot(page);
                        await HandleRandomPopup(page);
                        await ClickSportSection(page, sport);
                    }
                }
            }
        }


        private static async Task EnrichRugbyInlineOUAsync(
            IPage page,
            MatchData match
        )
        {
            var row = match.Row
                .Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]")
                .First;

            var grid = row.Locator(".gridInterernaQuotazioni");
            if (!await grid.IsVisibleAsync()) return;

            var lineEl = grid.Locator("span.uo-selezionato").First;
            if (!await lineEl.IsVisibleAsync()) return;

            string line = (await lineEl.InnerTextAsync()).Trim();

            var under = grid
                .Locator("p.titoloQuotazione:has-text('UNDER')")
                .Locator("xpath=ancestor::div[contains(@class,'contenitoreSingolaQuota')]//p[contains(@class,'tipoQuotazione_1')]");

            var over = grid
                .Locator("p.titoloQuotazione:has-text('OVER')")
                .Locator("xpath=ancestor::div[contains(@class,'contenitoreSingolaQuota')]//p[contains(@class,'tipoQuotazione_1')]");

            if (!await under.IsVisibleAsync() || !await over.IsVisibleAsync())
                return;

            match.OUTotals ??= new(StringComparer.OrdinalIgnoreCase);
            match.OUTotals[line] = new(StringComparer.OrdinalIgnoreCase)
            {
                ["UNDER"] = (await under.InnerTextAsync()).Trim(),
                ["OVER"] = (await over.InnerTextAsync()).Trim()
            };

            Console.WriteLine($"[RUGBY][OU] {match.Teams} {line}");
        }



        private static async Task EnsureRugbyUnderOverViewAsync(IPage page)
        {
            var root = page.Locator("#primo-blocco-sport");

            var macro = root.Locator(
                "div.elemento-macro.elementoDropdown[data-id='a-435']"
            ).First;

            if (!await macro.IsVisibleAsync(new() { Timeout = 2000 }))
            {
                Console.WriteLine("[RUGBY][OU] Under/Over macro not found");
                return;
            }

            var cls = await macro.GetAttributeAsync("class") ?? "";
            if (!cls.Contains("icona-selezionata"))
            {
                await macro.ScrollIntoViewIfNeededAsync();
                await macro.ClickAsync(new() { Force = true });
                await page.WaitForTimeoutAsync(400);
            }

            Console.WriteLine("[RUGBY][OU] Under/Over macro active");
        }


        private static async Task ReadTennisOUAndHandicapSequentialAsync(
            IPage page,
            MatchData match
        )
        {
            var row = match.Row
                .Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]")
                .First;

            var buttons = row.Locator("button.dropdown-toggle");
            int btnCount = await buttons.CountAsync();

            // Tennis sometimes only exposes 1 dropdown (O/U),
            // sometimes both (O/U + HCP)
            if (btnCount == 0)
                return;

            // =====================
            // 1️⃣ UNDER / OVER
            // =====================
            var ouBtn = buttons.Nth(0);

            try
            {
                await ouBtn.ClickAsync(new() { Force = true });

                var dropdown = page.Locator("#uo-box-dropdown.show").Last;
                await dropdown.WaitForAsync(new() { Timeout = 3000 });

                var lineAnchors = dropdown.Locator("a.dropdown-item.text-center");
                int lineCount = await lineAnchors.CountAsync();

                for (int i = 0; i < lineCount; i++)
                {
                    var lineEl = lineAnchors.Nth(i);
                    if (!await lineEl.IsVisibleAsync()) continue;

                    string line = (await lineEl.InnerTextAsync()).Trim();

                    var underQuote = lineEl
                        .Locator("xpath=following-sibling::div[1]//p[contains(@class,'tipoQuotazione_1')]");

                    var overQuote = lineEl
                        .Locator("xpath=following-sibling::div[2]//p[contains(@class,'tipoQuotazione_1')]");

                    if (!await underQuote.IsVisibleAsync() || !await overQuote.IsVisibleAsync())
                        continue;

                    match.OUTotals ??= new(StringComparer.OrdinalIgnoreCase);
                    if (!match.OUTotals.ContainsKey(line))
                        match.OUTotals[line] = new(StringComparer.OrdinalIgnoreCase);

                    match.OUTotals[line]["UNDER"] = (await underQuote.InnerTextAsync()).Trim();
                    match.OUTotals[line]["OVER"] = (await overQuote.InnerTextAsync()).Trim();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[TENNIS][OU] dropdown failed: " + ex.Message);
            }
            finally
            {
                try { await page.Keyboard.PressAsync("Escape"); } catch { }
                try { await page.EvaluateAsync("() => document.body.click()"); } catch { }
                await page.WaitForTimeoutAsync(150);
            }

            // =====================
            // 2️⃣ HANDICAP (if exists)
            // =====================
            if (btnCount < 2)
                return;

            var hcpBtn = buttons.Nth(1);

            try
            {
                await hcpBtn.ClickAsync(new() { Force = true });

                var dropdown = page.Locator("#uo-box-dropdown.show").Last;
                await dropdown.WaitForAsync(new() { Timeout = 3000 });

                var lineAnchors = dropdown.Locator("a.dropdown-item.text-center");
                int lineCount = await lineAnchors.CountAsync();

                for (int i = 0; i < lineCount; i++)
                {
                    var lineEl = lineAnchors.Nth(i);
                    if (!await lineEl.IsVisibleAsync()) continue;

                    string line = (await lineEl.InnerTextAsync()).Trim();

                    var oneQuote = lineEl
                        .Locator("xpath=following-sibling::div[1]//p[contains(@class,'tipoQuotazione_1')]");

                    var twoQuote = lineEl
                        .Locator("xpath=following-sibling::div[2]//p[contains(@class,'tipoQuotazione_1')]");

                    if (!await oneQuote.IsVisibleAsync() || !await twoQuote.IsVisibleAsync())
                        continue;

                    match.TTPlusHandicap ??= new(StringComparer.OrdinalIgnoreCase);
                    if (!match.TTPlusHandicap.ContainsKey(line))
                        match.TTPlusHandicap[line] = new(StringComparer.OrdinalIgnoreCase);

                    match.TTPlusHandicap[line]["1"] = (await oneQuote.InnerTextAsync()).Trim();
                    match.TTPlusHandicap[line]["2"] = (await twoQuote.InnerTextAsync()).Trim();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[TENNIS][HCP] dropdown failed: " + ex.Message);
            }
            finally
            {
                try { await page.Keyboard.PressAsync("Escape"); } catch { }
                try { await page.EvaluateAsync("() => document.body.click()"); } catch { }
                await page.WaitForTimeoutAsync(150);
            }
        }
        private static async Task EnrichRugbyInlineHandicapAsync(
            IPage page,
            MatchData match
        )
        {
            var row = match.Row
                .Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]")
                .First;

            var grid = row.Locator(".gridInterernaQuotazioni");
            if (!await grid.IsVisibleAsync()) return;

            var lineEl = grid.Locator("span.uo-selezionato").First;
            if (!await lineEl.IsVisibleAsync()) return;

            string line = (await lineEl.InnerTextAsync()).Trim();

            var one = grid
                .Locator("p.titoloQuotazione:has-text('1')")
                .Locator("xpath=ancestor::div[contains(@class,'contenitoreSingolaQuota')]//p[contains(@class,'tipoQuotazione_1')]");

            var two = grid
                .Locator("p.titoloQuotazione:has-text('2')")
                .Locator("xpath=ancestor::div[contains(@class,'contenitoreSingolaQuota')]//p[contains(@class,'tipoQuotazione_1')]");

            if (!await one.IsVisibleAsync() || !await two.IsVisibleAsync())
                return;

            match.TTPlusHandicap ??= new(StringComparer.OrdinalIgnoreCase);
            match.TTPlusHandicap[line] = new(StringComparer.OrdinalIgnoreCase)
            {
                ["1"] = (await one.InnerTextAsync()).Trim(),
                ["2"] = (await two.InnerTextAsync()).Trim()
            };

            Console.WriteLine($"[RUGBY][HCP] {match.Teams} {line}");
        }




        private static async Task<bool> ClickBasketOrBaseballGiocatoriAsync(IPage page)
        {
            var giocatori = page.Locator(
                "#xs-event-overlay-container div.elemento-macro.pointer[data-id='m-229']"
            ).First;

            // ✅ If not visible, skip match safely
            if (!await giocatori.IsVisibleAsync(new() { Timeout = 2000 }))
            {
                Console.WriteLine("⚠ [BASKET][MODAL] Giocatori macro not available for this match.");
                return false;
            }

            // Click it if not selected
            var cls = await giocatori.GetAttributeAsync("class") ?? "";
            if (!cls.Contains("icona-selezionata"))
            {
                await giocatori.ScrollIntoViewIfNeededAsync();
                await giocatori.ClickAsync(new() { Force = true });
                await page.WaitForTimeoutAsync(400);
            }

            Console.WriteLine("✅ [BASKET][MODAL] Giocatori macro clicked");
            return true;
        }



        private static async Task ReadBasketOUAndHandicapSequentialAsync(
        IPage page,
        MatchData match
    )
        {
            var row = match.Row
                .Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]")
                .First;

            var buttons = row.Locator("button.dropdown-toggle");
            int btnCount = await buttons.CountAsync();

            if (btnCount < 2)
            {
                Console.WriteLine("[BASKET] Dropdown buttons not found");
                return;
            }

            // =====================
            // 1️⃣ UNDER / OVER
            // =====================
            var ouBtn = buttons.Nth(0);

            try
            {
                await ouBtn.ClickAsync(new() { Force = true });

                await page.WaitForSelectorAsync(
                    "#uo-box-dropdown",
                    new() { Timeout = 3000, State = WaitForSelectorState.Attached }
                );

                var dropdown = page.Locator("#uo-box-dropdown.show").Last;

                // 🔥 iterate EACH LINE anchor
                var lineAnchors = dropdown.Locator("a.dropdown-item.text-center");
                int lineCount = await lineAnchors.CountAsync();

                for (int i = 0; i < lineCount; i++)
                {
                    var lineEl = lineAnchors.Nth(i);
                    if (!await lineEl.IsVisibleAsync()) continue;

                    string line = (await lineEl.InnerTextAsync()).Trim();

                    // UNDER = first following quota
                    var underQuote = lineEl
                        .Locator("xpath=following-sibling::div[1]//p[contains(@class,'tipoQuotazione_1')]");

                    // OVER = second following quota
                    var overQuote = lineEl
                        .Locator("xpath=following-sibling::div[2]//p[contains(@class,'tipoQuotazione_1')]");

                    if (!await underQuote.IsVisibleAsync() || !await overQuote.IsVisibleAsync())
                        continue;

                    if (!match.OUTotals.ContainsKey(line))
                        match.OUTotals[line] = new(StringComparer.OrdinalIgnoreCase);

                    match.OUTotals[line]["UNDER"] = (await underQuote.InnerTextAsync()).Trim();
                    match.OUTotals[line]["OVER"] = (await overQuote.InnerTextAsync()).Trim();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[BASKET][OU] dropdown failed: " + ex.Message);
            }
            finally
            {
                try { await page.Keyboard.PressAsync("Escape"); } catch { }
                try { await page.EvaluateAsync("() => document.body.click()"); } catch { }
                await page.WaitForTimeoutAsync(150);
            }

            // =====================
            // 2️⃣ HANDICAP
            // =====================
            var hcpBtn = buttons.Nth(1);

            try
            {
                await hcpBtn.ClickAsync(new() { Force = true });

                await page.WaitForSelectorAsync(
                    "#uo-box-dropdown",
                    new() { Timeout = 3000, State = WaitForSelectorState.Attached }
                );
                var dropdown = page.Locator("#uo-box-dropdown.show").Last;

                var lineAnchors = dropdown.Locator("a.dropdown-item.text-center");
                int lineCount = await lineAnchors.CountAsync();

                for (int i = 0; i < lineCount; i++)
                {
                    var lineEl = lineAnchors.Nth(i);
                    if (!await lineEl.IsVisibleAsync()) continue;

                    string line = (await lineEl.InnerTextAsync()).Trim();

                    var oneQuote = lineEl
                        .Locator("xpath=following-sibling::div[1]//p[contains(@class,'tipoQuotazione_1')]");

                    var twoQuote = lineEl
                        .Locator("xpath=following-sibling::div[2]//p[contains(@class,'tipoQuotazione_1')]");

                    if (!await oneQuote.IsVisibleAsync() || !await twoQuote.IsVisibleAsync())
                        continue;

                    if (!match.TTPlusHandicap.ContainsKey(line))
                        match.TTPlusHandicap[line] = new(StringComparer.OrdinalIgnoreCase);

                    match.TTPlusHandicap[line]["1"] = (await oneQuote.InnerTextAsync()).Trim();
                    match.TTPlusHandicap[line]["2"] = (await twoQuote.InnerTextAsync()).Trim();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[BASKET][HCP] dropdown failed: " + ex.Message);
            }
            finally
            {
                try { await page.Keyboard.PressAsync("Escape"); } catch { }
                try { await page.EvaluateAsync("() => document.body.click()"); } catch { }
                await page.WaitForTimeoutAsync(150);
            }
        }


        // DomusScraper.cs  (add inside DomusScraper class)
        public static async Task RunSinglePageAsync(IPage page, string? startSport = null)
        {
            string? teamsKey = null;
            Console.WriteLine("Navigating to Domusbet...");
            await page.GotoAsync("https://www.domusbet.it/scommesse-sportive", new()
            {
                WaitUntil = WaitUntilState.Load,
                Timeout = 60000
            });

            // Pre-empt cookie banner
            try
            {
                await page.EvaluateAsync(@"() => {
            const p = document.querySelector('#CybotCookiebotDialog');
            if (p) p.remove();
        }");
            }
            catch { }

            await HandleCookiebot(page);
            await HandleRandomPopup(page);

            // Ensure sports present
            await page.WaitForSelectorAsync(".card.elemento-competizioni-widget .titolo-accordion a", new() { Timeout = 15000 });

            var sports = await GetSports(page);

            // Optional startSport narrowing (same logic you already had)
            // Optional startSport narrowing (only if provided)
            if (!string.IsNullOrWhiteSpace(startSport))
            {
                string wanted = startSport.Trim();
                if (wanted.Equals("American Football", StringComparison.OrdinalIgnoreCase) ||
                    wanted.Equals("NFL", StringComparison.OrdinalIgnoreCase) ||
                    wanted.Equals("Football Americano", StringComparison.OrdinalIgnoreCase))
                {
                    wanted = "Football Americano";
                }
                else if (wanted.Equals("Soccer", StringComparison.OrdinalIgnoreCase) ||
                         wanted.Equals("Football", StringComparison.OrdinalIgnoreCase))
                {
                    wanted = "Calcio";
                }
                else if (wanted.Equals("Basketball", StringComparison.OrdinalIgnoreCase))
                {
                    wanted = "Pallacanestro";
                }
                else if (wanted.Equals("Ice Hockey", StringComparison.OrdinalIgnoreCase) ||
                     wanted.Equals("Ice-Hockey", StringComparison.OrdinalIgnoreCase) ||
                     wanted.Equals("Hockey", StringComparison.OrdinalIgnoreCase))
                    wanted = "Hockey su ghiaccio";
                else if (wanted.Equals("Baseball", StringComparison.OrdinalIgnoreCase))
                    wanted = "Baseball";


                var filtered = sports.Where(s => s.Equals(wanted, StringComparison.OrdinalIgnoreCase)).ToList();

                // small fallback: allow matching "Basket" vs "Pallacanestro"
                if (filtered.Count == 0 && wanted.Equals("Pallacanestro", StringComparison.OrdinalIgnoreCase))
                    filtered = sports.Where(s => s.Equals("Basket", StringComparison.OrdinalIgnoreCase) ||
                                                 s.Equals("Pallacanestro", StringComparison.OrdinalIgnoreCase)).ToList();

                // soft contains last resort
                if (filtered.Count == 0)
                    filtered = sports.Where(s => s.IndexOf(wanted, StringComparison.OrdinalIgnoreCase) >= 0).ToList();

                if (filtered.Count == 0)
                {
                    Console.WriteLine($"⚠ '{startSport}' not found. Available: {string.Join(", ", sports)}");
                    return;
                }

                sports = filtered;
            }


            if (sports.Count == 0)
            {
                Console.WriteLine("⚠ No sports found.");
                return;
            }

            foreach (var sport in sports)
            {
                Console.WriteLine($"\n=== Processing sport: {sport} ===");
                await ClickSportSection(page, sport);
                // Focus navigation on American Football only


                await HandleRandomPopup(page);

                var leagues = await GetLeagueLabelsForSport(page);

                // 🔽 START FROM SERIE A
                // if (sport.Equals("Calcio", StringComparison.OrdinalIgnoreCase))
                // {
                //     var idx = leagues.FindIndex(l =>
                //         l.Equals("Italia - Serie A", StringComparison.OrdinalIgnoreCase) ||
                //         l.Equals("Serie A", StringComparison.OrdinalIgnoreCase));

                //     if (idx >= 0)
                //     {
                //         leagues = leagues.Skip(idx).ToList();
                //         Console.WriteLine($"⚽ Starting from league: {leagues.First()}");
                //     }
                //     else
                //     {
                //         Console.WriteLine("⚠ Serie A not found, processing all leagues");
                //     }
                // }

                foreach (var league in leagues)
                {
                    Console.WriteLine($"\n--- League: {league} ---");
                    await HandleRandomPopup(page);

                    // 🔴 MARATHON-STYLE RESET (ONLY ADDITION)
                    await UncheckAllLeagues_Domusbet(page);

                    // ✅ click ONE league, not accumulated
                    await ClickLeagueAndLoadOdds(page, league);

                    var matches = await ExtractOddsAsync(page);

                    if (matches.Count == 0)
                    {
                        Console.WriteLine($"⚠ No fixtures found for league: {league}. Going back...");

                        // ✅ GO BACK to league selector page
                        await page.GotoAsync("https://www.domusbet.it/scommesse-sportive", new()
                        {
                            WaitUntil = WaitUntilState.Load,
                            Timeout = 60000
                        });

                        // ✅ Re-handle popups
                        await HandleCookiebot(page);
                        await HandleRandomPopup(page);

                        // ✅ Re-open the sport section
                        await ClickSportSection(page, sport);

                        // ✅ Continue with next league
                        continue;
                    }


                    if (sport.Equals("Calcio", StringComparison.OrdinalIgnoreCase))
                    {
                        await EnsureOUMacroStrictAsync(page);
                    }
                    // 🏀 BASKETBALL: O/U + HANDICAP (per-row, NO MATCH MODE)
                    if (sport.Equals("Pallacanestro", StringComparison.OrdinalIgnoreCase)
                        || sport.Equals("Basket", StringComparison.OrdinalIgnoreCase))
                    {
                        Console.WriteLine("[BASKET] Extracting O/U + Handicap per row (RunSinglePageAsync)");

                        await page.WaitForTimeoutAsync(300);

                        foreach (var m in matches)
                        {
                            if (m.Row == null) continue;
                            await ReadBasketOUAndHandicapSequentialAsync(page, m);
                        }
                    }
                    if (sport.Equals("Tennis", StringComparison.OrdinalIgnoreCase))
                    {
                        Console.WriteLine("[TENNIS] Extracting O/U + Handicap per row (RunSinglePageAsync)");

                        await page.WaitForTimeoutAsync(300);

                        foreach (var m in matches)
                        {
                            if (m.Row == null) continue;
                            await ReadTennisOUAndHandicapSequentialAsync(page, m);
                        }
                    }


                    else if (sport.Equals("Rugby", StringComparison.OrdinalIgnoreCase))
                    {
                        Console.WriteLine("[RUGBY] Extracting INLINE O/U + Handicap (RunSinglePageAsync)");

                        await page.WaitForTimeoutAsync(300);

                        // 1️⃣ UNDER / OVER (INLINE)
                        await EnsureRugbyUnderOverViewAsync(page);
                        foreach (var m in matches)
                        {
                            if (m.Row == null) continue;
                            await EnrichRugbyInlineOUAsync(page, m);
                        }

                        // 2️⃣ HANDICAP (INLINE)
                        await EnsureRugbyHandicapViewAsync(page);
                        foreach (var m in matches)
                        {
                            if (m.Row == null) continue;
                            await EnrichRugbyInlineHandicapAsync(page, m);
                        }
                    }

                    else if (sport.Equals("Baseball", StringComparison.OrdinalIgnoreCase))
                    {
                        Console.WriteLine("[BASEBALL] Extracting O/U + Handicap per row");

                        await page.WaitForTimeoutAsync(300);

                        foreach (var m in matches)
                        {
                            if (m.Row == null) continue;
                            await ReadBaseballOUAndHandicapSequentialAsync(page, m);
                        }
                    }








                    // ⚽ soccer only
                    if (sport.Equals("Calcio", StringComparison.OrdinalIgnoreCase))
                    {
                        var giocatoriByMatch = await CollectGiocatoriCalcioByMatchAsync(page);

                        foreach (var m in matches)
                        {
                            var key = CanonTeamsKey(m.Teams);

                            if (giocatoriByMatch.TryGetValue(key, out var markets) && markets.Count > 0)
                            {
                                m.GiocatoreCalcio = markets;
                                Console.WriteLine($"[DEBUG][BULK][SINGLE] {m.Teams} GiocatoreCalcio = COUNT={markets.Count}");
                            }
                            else
                            {
                                Console.WriteLine($"[DEBUG][BULK][SINGLE] {m.Teams} GiocatoreCalcio = NOT FOUND");
                            }

                            // ✅ NEW: O/U 2.5 only (Marathon-style)
                            var rows = page.Locator(".tabellaQuoteSquadre")
                                      .Filter(new() { HasTextString = m.Teams.Split(" vs ")[0] });

                            var rowCount = await rows.CountAsync();
                            Console.WriteLine($"[OU][SOCCER] Match '{m.Teams}' row candidates = {rowCount}");

                            if (rowCount == 0)
                            {
                                Console.WriteLine($"[OU][SOCCER][WARN] No row found for '{m.Teams}'");
                                continue;
                            }

                            await EnrichSoccerOU25Async(page, rows.First, m.OUTotals);

                        }
                    }
                    // 👆 AFTER base odds + O/U + giocatori
                    if (
                        sport.Equals("Calcio", StringComparison.OrdinalIgnoreCase) ||
                        sport.Equals("Pallacanestro", StringComparison.OrdinalIgnoreCase) ||
                        sport.Equals("Basket", StringComparison.OrdinalIgnoreCase)
                    )
                    {
                        // ================= MATCH-MODE PHASE =================
                        Console.WriteLine("🚪 Starting per-match modal phase");

                        // Take a snapshot count ONCE
                        var teamRows = page.Locator(".tabellaQuoteSquadre.pointer");
                        int total = await teamRows.CountAsync();

                        Console.WriteLine($"🎯 Found {total} matches");

                        for (int i = 0; i < total; i++)
                        {
                            // Re-query every iteration to avoid stale handles
                            teamRows = page.Locator(".tabellaQuoteSquadre.pointer");

                            if (i >= await teamRows.CountAsync())
                                break;

                            var row = teamRows.Nth(i);

                            Console.WriteLine($"➡ Opening match {i + 1}/{total}");
                            await row.ScrollIntoViewIfNeededAsync();
                            await page.WaitForTimeoutAsync(300);

                            await row.ClickAsync(new() { Force = true });

                            // 🔒 MATCH MODE (Giocatori only)

                            // 1) Resolve teamsKey FIRST (needed for Basket Giocatori)
                            string? teamsKeyy = null;

                            try
                            {
                                var bolds = await row.Locator("p.font-weight-bold").AllInnerTextsAsync();
                                var t = bolds
                                    .Select(x => x?.Replace('\u00A0', ' ').Trim())
                                    .Where(x => !string.IsNullOrWhiteSpace(x) &&
                                                !x.Equals("vs", StringComparison.OrdinalIgnoreCase))
                                    .Take(2)
                                    .ToList();

                                if (t.Count == 2)
                                    teamsKeyy = $"{t[0]} vs {t[1]}";
                            }
                            catch { }

                            Dictionary<string,
                                Dictionary<string,
                                    Dictionary<string,
                                        Dictionary<string, string>>>>? giocatori = null;

                            // 2) Run correct handler
                            if (sport.Equals("Calcio", StringComparison.OrdinalIgnoreCase))
                            {
                                giocatori = await HandleMatchMode_GiocatoriAsync(page, pauseMs: 2000);
                            }
                            else if (sport.Equals("Pallacanestro", StringComparison.OrdinalIgnoreCase) ||
            sport.Equals("Basket", StringComparison.OrdinalIgnoreCase))
                            {
                                if (string.IsNullOrWhiteSpace(teamsKeyy))
                                {
                                    Console.WriteLine("⚠ [BASKET][MODAL] teamsKey is null/empty, skipping.");
                                    await SafeCloseOverlayAsync(page);
                                    continue;
                                }

                                Console.WriteLine($"🏀 [BASKET][MODAL] Extracting Giocatori markets for {teamsKeyy}");

                                giocatori = await HandleMatchMode_GiocatoriBasketAsync(
                                    page,
                                    teamsKeyy,
                                    pauseMs: 2000
                                );

                                if (giocatori == null || giocatori.Count == 0)
                                {
                                    Console.WriteLine("⚠ [BASKET][MODAL] No Giocatori extracted.");
                                    await SafeCloseOverlayAsync(page);
                                    continue;
                                }

                                Console.WriteLine($"✅ [BASKET][MODAL] Extracted {giocatori.Count} markets");
                            }

                            // 3) Attach to correct property
                            if (giocatori != null && giocatori.Count > 0 && !string.IsNullOrWhiteSpace(teamsKeyy))
                            {
                                var matchData = matches.FirstOrDefault(m =>
                                    CanonTeamsKey(m.Teams) == CanonTeamsKey(teamsKeyy));


                                if (matchData != null)
                                {
                                    if (sport.Equals("Calcio", StringComparison.OrdinalIgnoreCase))
                                    {
                                        matchData.GiocatoreCalcio = giocatori;
                                        Console.WriteLine($"✅ [SINGLE][MODAL] {teamsKey} GiocatoreCalcio attached COUNT={giocatori.Count}");
                                    }
                                    else
                                    {
                                        matchData.GiocatoreBasket = giocatori;
                                        Console.WriteLine($"✅ [SINGLE][MODAL] {teamsKey} GiocatoreBasket attached COUNT={giocatori.Count}");
                                    }
                                }
                                else
                                {
                                    Console.WriteLine($"⚠ [SINGLE][MODAL] MatchData not found for {teamsKey}");
                                }
                            }
                            else
                            {
                                Console.WriteLine("↪ [SINGLE][MODAL] Giocatori empty, nothing attached");
                            }

                        }

                        // Small settle before next iteration
                        await page.WaitForTimeoutAsync(400);
                    }

                    Console.WriteLine("✅ All matches processed");

                    foreach (var m in matches)
                    {
                        if (sport.Equals("Calcio", StringComparison.OrdinalIgnoreCase))
                        {
                            Console.WriteLine(
                                $"[DEBUG][PRE-TRANSFORM] {m.Teams} GiocatoreCalcio = " +
                                (m.GiocatoreCalcio == null ? "NULL" : $"COUNT={m.GiocatoreCalcio.Count}")
                            );
                        }
                    }

                    await TransformAndExportAsync(
                        $"{sport}_{league.Replace(" ", "_")}.json",
                        matches,
                        sport,
                        league
                    );


                    // Back to home for the next league
                    await page.GotoAsync("https://www.domusbet.it/scommesse-sportive", new()
                    {
                        WaitUntil = WaitUntilState.Load,
                        Timeout = 60000
                    });

                    // handle popups again
                    try
                    {
                        await page.EvaluateAsync(@"() => {
                    const p = document.querySelector('#CybotCookiebotDialog');
                    if (p) p.remove();
                }");
                    }
                    catch { }

                    await HandleCookiebot(page);
                    await HandleRandomPopup(page);

                    await ClickSportSection(page, sport);
                }
            }
        }

        private static async Task<(string line, string under, string over)?>
ExtractSoccerCompactInlineOUAsync(ILocator row)
        {
            try
            {
                // Selected line (e.g. "2.5")
                var lineEl = row.Locator("span.uo-selezionato").First;
                if (!await lineEl.IsVisibleAsync())
                    return null;

                var line = (await lineEl.InnerTextAsync())
                    .Trim()
                    .Replace(",", ".");

                // The two visible odds boxes (UN / OV)
                var boxes = row.Locator(
                    ".gridInterernaQuotazioni > .contenitoreSingolaQuota"
                );

                if (await boxes.CountAsync() < 2)
                    return null;

                string? under = null;
                string? over = null;

                int count = await boxes.CountAsync();
                for (int i = 0; i < count; i++)
                {
                    var box = boxes.Nth(i);

                    var label = (await box
                        .Locator(".titoloQuotazione")
                        .InnerTextAsync())
                        .Trim()
                        .ToUpperInvariant();

                    var value = (await box
                        .Locator(".tipoQuotazione_1")
                        .InnerTextAsync())
                        .Trim();

                    if (label == "UN") under = value;
                    else if (label == "OV") over = value;
                }

                if (under != null || over != null)
                    return (line, under ?? "", over ?? "");

                return null;
            }
            catch
            {
                return null;
            }
        }


        private static async Task ReadBaseballOUAndHandicapSequentialAsync(
          IPage page,
          MatchData match
      )
        {
            var row = match.Row
                .Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]")
                .First;

            var buttons = row.Locator("button.dropdown-toggle");
            int btnCount = await buttons.CountAsync();

            if (btnCount < 2)
            {
                Console.WriteLine("[BASEBALL] Dropdown buttons not found");
                return;
            }

            // =====================
            // 1️⃣ UNDER / OVER
            // =====================
            var ouBtn = buttons.Nth(0);

            try
            {
                await ouBtn.ClickAsync(new() { Force = true });

                await page.WaitForSelectorAsync(
                    "#uo-box-dropdown",
                    new() { Timeout = 3000, State = WaitForSelectorState.Attached }
                );

                var dropdown = page.Locator("#uo-box-dropdown.show").Last;
                var lines = dropdown.Locator("a.dropdown-item.text-center");

                int count = await lines.CountAsync();

                for (int i = 0; i < count; i++)
                {
                    var lineEl = lines.Nth(i);
                    if (!await lineEl.IsVisibleAsync()) continue;

                    string line = (await lineEl.InnerTextAsync()).Trim();

                    var under = lineEl
                        .Locator("xpath=following-sibling::div[1]//p[contains(@class,'tipoQuotazione_1')]");

                    var over = lineEl
                        .Locator("xpath=following-sibling::div[2]//p[contains(@class,'tipoQuotazione_1')]");

                    if (!await under.IsVisibleAsync() || !await over.IsVisibleAsync())
                        continue;

                    if (!match.OUTotals.ContainsKey(line))
                        match.OUTotals[line] = new(StringComparer.OrdinalIgnoreCase);

                    match.OUTotals[line]["UNDER"] = (await under.InnerTextAsync()).Trim();
                    match.OUTotals[line]["OVER"] = (await over.InnerTextAsync()).Trim();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[BASEBALL][OU] failed: " + ex.Message);
            }
            finally
            {
                try { await page.Keyboard.PressAsync("Escape"); } catch { }
                try { await page.EvaluateAsync("() => document.body.click()"); } catch { }
                await page.WaitForTimeoutAsync(150);
            }

            // =====================
            // 2️⃣ HANDICAP
            // =====================
            var hcpBtn = buttons.Nth(1);

            try
            {
                await hcpBtn.ClickAsync(new() { Force = true });

                await page.WaitForSelectorAsync(
                    "#uo-box-dropdown",
                    new() { Timeout = 3000, State = WaitForSelectorState.Attached }
                );

                var dropdown = page.Locator("#uo-box-dropdown.show").Last;
                var lines = dropdown.Locator("a.dropdown-item.text-center");

                int count = await lines.CountAsync();

                for (int i = 0; i < count; i++)
                {
                    var lineEl = lines.Nth(i);
                    if (!await lineEl.IsVisibleAsync()) continue;

                    string line = (await lineEl.InnerTextAsync()).Trim();

                    var one = lineEl
                        .Locator("xpath=following-sibling::div[1]//p[contains(@class,'tipoQuotazione_1')]");

                    var two = lineEl
                        .Locator("xpath=following-sibling::div[2]//p[contains(@class,'tipoQuotazione_1')]");

                    if (!await one.IsVisibleAsync() || !await two.IsVisibleAsync())
                        continue;

                    if (!match.TTPlusHandicap.ContainsKey(line))
                        match.TTPlusHandicap[line] = new(StringComparer.OrdinalIgnoreCase);

                    match.TTPlusHandicap[line]["1"] = (await one.InnerTextAsync()).Trim();
                    match.TTPlusHandicap[line]["2"] = (await two.InnerTextAsync()).Trim();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[BASEBALL][HCP] failed: " + ex.Message);
            }
            finally
            {
                try { await page.Keyboard.PressAsync("Escape"); } catch { }
                try { await page.EvaluateAsync("() => document.body.click()"); } catch { }
                await page.WaitForTimeoutAsync(150);
            }
        }


        private static async Task<(string line, string under, string over)?>
        ExtractSoccerInlineOUFromGridAsync(ILocator row)
        {
            try
            {
                // Read visible column headers (e.g. "UNDER 2.5", "OVER 2.5")
                var headers = row.Locator(".titoloQuotazione");
                int hCount = await headers.CountAsync();

                string? line = null;
                string? under = null;
                string? over = null;

                for (int i = 0; i < hCount; i++)
                {
                    var text = (await headers.Nth(i).InnerTextAsync())?.Trim();
                    if (string.IsNullOrWhiteSpace(text)) continue;

                    // Example: "UNDER 2.5"
                    var m = Regex.Match(text, @"(UNDER|OVER)\s+([\d.,]+)", RegexOptions.IgnoreCase);
                    if (!m.Success) continue;

                    var side = m.Groups[1].Value.ToUpperInvariant();
                    var rawLine = m.Groups[2].Value.Replace(",", ".");
                    line ??= rawLine;

                    // Read the corresponding odd value
                    var cell = headers.Nth(i).Locator("xpath=ancestor::div[contains(@class,'contenitoreSingolaQuota')]");
                    var value = await cell.Locator(".tipoQuotazione_1").InnerTextAsync();

                    if (side == "UNDER") under = value?.Trim();
                    if (side == "OVER") over = value?.Trim();
                }

                if (line != null && (under != null || over != null))
                    return (line, under ?? "", over ?? "");

                return null;
            }
            catch
            {
                return null;
            }
        }


        private static async Task EnrichSoccerOU25Async(
            IPage page,
            ILocator matchRow,
            Dictionary<string, Dictionary<string, string>> ou)
        {
            var row = matchRow.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First;
            // 1️⃣ COMPACT INLINE (UN / OV layout)
            var compact = await ExtractSoccerCompactInlineOUAsync(row);
            if (compact.HasValue)
            {
                var (rawLine, under, over) = compact.Value;
                var line = NormalizeOUTotalLine(rawLine);

                Console.WriteLine($"[OU][SOCCER][COMPACT] line={line} U={under} O={over}");

                if (line == "2.5")
                {
                    var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                    if (!string.IsNullOrWhiteSpace(under))
                        sides["UNDER"] = under;

                    if (!string.IsNullOrWhiteSpace(over))
                        sides["OVER"] = over;

                    if (sides.Count > 0)
                    {
                        ou["2.5"] = sides;
                        Console.WriteLine("[OU][SOCCER][COMPACT] ✅ captured 2.5");
                        return;
                    }
                }
            }


            // 1) INLINE
            // ---------- INLINE (Marathon-style) ----------
            var inline = await ExtractSoccerInlineOUFromGridAsync(row);
            if (inline.HasValue)
            {
                var (rawLine, under, over) = inline.Value;
                var line = NormalizeOUTotalLine(rawLine);

                Console.WriteLine($"[OU][SOCCER][GRID] line={line} U={under} O={over}");

                if (line == "2.5")
                {
                    var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    if (!string.IsNullOrWhiteSpace(under)) sides["UNDER"] = under;
                    if (!string.IsNullOrWhiteSpace(over)) sides["OVER"] = over;

                    if (sides.Count > 0)
                    {
                        ou["2.5"] = sides;
                        Console.WriteLine("[OU][SOCCER][GRID] ✅ captured 2.5 inline");
                        return;
                    }
                }
            }
            else
            {
                Console.WriteLine("[OU][SOCCER][GRID] no inline grid O/U found");
            }
            if (inline.HasValue)
            {
                var (rawLine, under, over) = inline.Value;

                var line = NormalizeOUTotalLine(rawLine);
                if (line == "2.5")
                {
                    var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                    if (!string.IsNullOrWhiteSpace(under))
                        sides["UNDER"] = under.Trim();

                    if (!string.IsNullOrWhiteSpace(over))
                        sides["OVER"] = over.Trim();

                    if (sides.Count > 0)
                    {
                        ou["2.5"] = sides;
                        return;
                    }
                }
            }

            // 2) DROPDOWN
            var btn = row.Locator("button.dropdown-toggle").First;
            if (!await btn.IsVisibleAsync()) return;

            try
            {
                await btn.ClickAsync();
                await page.WaitForSelectorAsync(".dropdown-menu.show", new() { Timeout = 800 });

                var tuples = await ParseNearestOUTotalMenuAsync(page, btn);
                foreach (var (raw, under, over) in tuples)
                {
                    var line = NormalizeOUTotalLine(raw);
                    if (line != "2.5") continue;

                    var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    if (!string.IsNullOrWhiteSpace(under)) sides["UNDER"] = under.Trim();
                    if (!string.IsNullOrWhiteSpace(over)) sides["OVER"] = over.Trim();

                    if (sides.Count > 0)
                    {
                        ou["2.5"] = sides;
                        break;
                    }
                }
            }
            finally
            {
                try { await btn.ClickAsync(new() { Force = true }); } catch { }
            }
        }


        private static async Task<List<string>> GetLeagueLabelsForSport(IPage page)
        {
            var leagues = new List<string>();

            var labels = page.Locator("label.custom-control-label");
            int count = await labels.CountAsync();

            for (int i = 0; i < count; i++)
            {
                string text = "";
                try
                {
                    text = (await labels.Nth(i).InnerTextAsync()).Trim();
                }
                catch { }

                if (!string.IsNullOrWhiteSpace(text))
                    leagues.Add(text);
            }

            return leagues.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }




        private static async Task HandleCookiebot(IPage page)
        {
            try
            {
                Console.WriteLine("Checking for Cookiebot popup...");

                for (int attempt = 0; attempt < 5; attempt++)
                {
                    bool popupVisible = await page.Locator("#CybotCookiebotDialog").IsVisibleAsync(new() { Timeout = 2000 });

                    if (popupVisible)
                    {
                        Console.WriteLine($"Cookiebot popup detected. Attempt {attempt + 1}/5");

                        await page.EvaluateAsync(@"() => {
                            const popup = document.querySelector('#CybotCookiebotDialog');
                            if (popup) popup.remove();
                        }");

                        await page.WaitForTimeoutAsync(500);

                        if (!await page.Locator("#CybotCookiebotDialog").IsVisibleAsync(new() { Timeout = 1000 }))
                        {
                            Console.WriteLine("✅ Cookiebot popup successfully removed.");
                            return;
                        }

                        Console.WriteLine("⚠ Popup still visible. Retrying...");
                    }
                    else
                    {
                        Console.WriteLine("No Cookiebot popup detected.");
                        return;
                    }
                }

                Console.WriteLine("⚠ Trying fallback click...");

                await page.EvaluateAsync(@"() => {
                    const declineBtn = document.querySelector('#CybotCookiebotDialogBodyButtonDecline');
                    const acceptBtn = document.querySelector('#CybotCookiebotDialogBodyLevelButtonLevelOptinAllowAll');
                    if (declineBtn) declineBtn.click();
                    else if (acceptBtn) acceptBtn.click();
                }");

                await page.WaitForTimeoutAsync(1000);

                if (!await page.Locator("#CybotCookiebotDialog").IsVisibleAsync(new() { Timeout = 2000 }))
                {
                    Console.WriteLine("✅ Cookiebot popup dismissed with fallback click.");
                }
                else
                {
                    Console.WriteLine("❌ Cookiebot popup could not be dismissed.");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error handling Cookiebot popup: {ex.Message}");
            }
        }

        private static async Task<List<string>> GetSports(IPage page)
        {
            var sportsElements = page.Locator(".card.elemento-competizioni-widget .titolo-accordion a");
            int count = await sportsElements.CountAsync();
            var sports = new List<string>();

            for (int i = 0; i < count; i++)
            {
                string sportName = (await sportsElements.Nth(i).InnerTextAsync()).Trim();
                if (!string.IsNullOrEmpty(sportName))
                    sports.Add(sportName);
            }

            return sports;
        }

        private static async Task ClickSportSection(IPage page, string sportName)
        {
            Console.WriteLine($"=== Processing sport: {sportName.ToUpper()} ===");
            Console.WriteLine($"Waiting for '{sportName}' section...");

            try
            {
                var sportLinks = page.Locator(".card.elemento-competizioni-widget .titolo-accordion a");
                int count = await sportLinks.CountAsync();
                bool sportFound = false;

                for (int i = 0; i < count; i++)
                {
                    var link = sportLinks.Nth(i);
                    string text = (await link.InnerTextAsync()).Trim();

                    if (text.Equals(sportName, StringComparison.OrdinalIgnoreCase))
                    {
                        Console.WriteLine($"Clicking on '{sportName}' section...");
                        await HandleRandomPopup(page);
                        await link.ClickAsync();
                        await page.WaitForTimeoutAsync(2000);
                        sportFound = true;
                        break;
                    }
                }

                if (!sportFound)
                    Console.WriteLine($"'{sportName}' section not found!");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error clicking on sport section '{sportName}': {ex.Message}");
            }
        }

        private static async Task<List<string>> GetLeaguesForSport(IPage page)
        {
            var leagueElements = page.Locator(".box-paese .nome-paese");
            int count = await leagueElements.CountAsync();
            var leagues = new List<string>();

            for (int i = 0; i < count; i++)
            {
                string leagueName = (await leagueElements.Nth(i).InnerTextAsync()).Trim();
                if (!string.IsNullOrEmpty(leagueName))
                    leagues.Add(leagueName);
            }

            return leagues;
        }

        private static async Task ClickLeagueAndLoadOdds(IPage page, string leagueName)
        {
            Console.WriteLine($"Selecting league checkbox: {leagueName}");

            // 🔴 IMPORTANT: click the LEAGUE CHECKBOX LABEL, NOT the country header
            var leagueLabel = page.Locator(
                "label.custom-control-label",
                new PageLocatorOptions { HasTextString = leagueName }
            ).First;

            if (!await leagueLabel.IsVisibleAsync())
            {
                Console.WriteLine($"❌ League checkbox not found: {leagueName}");
                throw new Exception("League selector missing (need page reset)");
            }


            await HandleRandomPopup(page);

            // Click the checkbox label (this selects ONE league only)
            await leagueLabel.ScrollIntoViewIfNeededAsync();
            await leagueLabel.ClickAsync();
            await page.WaitForTimeoutAsync(500);
            // 🔍 DEBUG: how many leagues are actually selected?
            Console.WriteLine(
                "Checked leagues: " +
                await page.Locator("input.custom-control-input:checked").CountAsync()
            );


            // ▶ click play arrow (unchanged)
            var arrowButton = page.Locator(".widget-sel a:has(i.fas.fa-play)");

            if (!await arrowButton.IsVisibleAsync())
            {
                Console.WriteLine("❌ ▶ play arrow not visible");
                return;
            }

            // Wait until enabled
            for (int i = 0; i < 10; i++)
            {
                var disabled = await arrowButton.GetAttributeAsync("href-disabled");
                if (disabled == null) break;
                await page.WaitForTimeoutAsync(300);
            }

            Console.WriteLine("▶ Clicking play arrow...");
            await arrowButton.ClickAsync();

            // Wait for fixtures
            for (int i = 0; i < 10; i++)
            {
                if (await page.Locator(".tabellaQuoteSquadre").CountAsync() > 0)
                {
                    Console.WriteLine("✅ Fixtures loaded");
                    return;
                }
                await page.WaitForTimeoutAsync(500);
            }

            Console.WriteLine("⚠ Fixtures not detected, continuing anyway");
        }



        // === Eurobet-compatible models (numeric odds) ===
        public class OddsSchemaOutNode
        {
            [JsonPropertyName("U")] public double? U { get; set; }
            [JsonPropertyName("O")] public double? O { get; set; }
        }

        public class OddsSchemaHcapNode
        {
            [JsonPropertyName("1")] public double? One { get; set; }
            [JsonPropertyName("2")] public double? Two { get; set; }
        }


        private static async Task UncheckAllLeagues_Domusbet(IPage page)
        {
            var checkedLeagues = page.Locator(
                "label.custom-control-label input[type='checkbox']:checked"
            );

            int count = await checkedLeagues.CountAsync();
            for (int i = 0; i < count; i++)
            {
                await checkedLeagues.Nth(i).ClickAsync();
                await page.WaitForTimeoutAsync(100);
            }
        }


        // Loose numeric parser: "1,85" → 1.85; returns null if not numeric
        private static double? TryParseDoubleLoose(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            s = s.Trim().Replace(",", ".");
            if (double.TryParse(s, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var v)) return v;
            return null;
        }

        // Extract a numeric key like "+3.5", "-2", "2.5" → "+3.5" / "-2" / "2.5" (as text)
        private static string ExtractNumericKey(string? raw, bool allowSign)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            var t = raw.Trim().Replace(",", ".").Replace("\u00A0", " ");
            var m = System.Text.RegularExpressions.Regex.Match(
                t, allowSign ? @"[+\-]?\d+(?:\.\d+)?" : @"\d+(?:\.\d+)?");
            return m.Success ? m.Value : "";
        }

        // ===== ADD: generic macro selector by data-id (header buttons) =====

        // ===== ADD: American Football 3-phase extraction (1-X-2 -> U/O -> Handicap) =====
        // === NEW: American Football 3-phase extractor (1-X-2 → Under/Over → Handicap) ===

        // Click a macro by preferred data-ids, else by visible <p> text.
        // Skips 'Antepost' strips, closes open dropdowns, retries + scrolls into view.
        private static async Task<bool> EnsureMacroByDataIdOrTextAsync(
            IPage page,
            IEnumerable<string> dataIds,                 // e.g. new[] { "a-1454" }
            IEnumerable<string> labelFallbacks           // e.g. new[] { "T/T Handicap", "Handicap" }
        )
        {
            try
            {
                // Close any open dropdowns that might block clicks
                try
                {
                    if (await page.Locator(".dropdown-menu.show").CountAsync() > 0)
                    {
                        await page.EvaluateAsync("() => document.body.click()");
                        await page.WaitForTimeoutAsync(120);
                    }
                }
                catch { }

                // 1) Try by data-id (fast + precise)
                foreach (var id in dataIds ?? Array.Empty<string>())
                {
                    var sel = $"div.elemento-macro.elementoDropdown[data-id='{id}']";
                    var btn = page.Locator(sel).First;
                    if (await btn.IsVisibleAsync(new() { Timeout = 400 }))
                    {
                        var cls = await btn.GetAttributeAsync("class") ?? "";
                        if (cls.Contains("icona-selezionata", StringComparison.OrdinalIgnoreCase)) return true;

                        await btn.ScrollIntoViewIfNeededAsync();
                        await btn.ClickAsync(new() { Timeout = 1500 });
                        await page.WaitForTimeoutAsync(300);

                        // verify selected
                        cls = await btn.GetAttributeAsync("class") ?? "";
                        if (cls.Contains("icona-selezionata", StringComparison.OrdinalIgnoreCase)) return true;
                    }
                }

                // 2) Fallback by text (avoid "Antepost" bars)
                var strip = page.Locator("div.elemento-macro.elementoDropdown:has(p)").Filter(new()
                {
                    HasNotTextString = "Antepost"
                });

                int n = 0; try { n = await strip.CountAsync(); } catch { }
                if (n == 0) return false;

                // Try the closest strip to the odds grid center
                var center = await page.EvaluateAsync<(double x, double y)>(@"() => {
            const r = (document.querySelector('#primo-blocco-sport') || document.body).getBoundingClientRect();
            return {x:(r.left+r.right)/2, y:(r.top+r.bottom)/2};
        }");

                var wantedTexts = new HashSet<string>(
                    (labelFallbacks ?? Array.Empty<string>()).Select(s => s.Trim()),
                    StringComparer.OrdinalIgnoreCase
                );

                int bestIdx = -1;
                double best = double.PositiveInfinity;
                for (int i = 0; i < n; i++)
                {
                    var m = strip.Nth(i);
                    bool vis = false; try { vis = await m.IsVisibleAsync(new() { Timeout = 250 }); } catch { }
                    if (!vis) continue;

                    string t = ""; try { t = (await m.Locator("p").InnerTextAsync())?.Trim() ?? ""; } catch { }
                    if (string.IsNullOrEmpty(t)) continue;

                    if (!wantedTexts.Any(lbl => t.IndexOf(lbl, StringComparison.OrdinalIgnoreCase) >= 0))
                        continue;

                    var handle = await m.ElementHandleAsync();
                    if (handle == null) continue;

                    double score = await page.EvaluateAsync<double>(@"({ el, cx, cy }) => {
                const r = el.getBoundingClientRect(); const x=(r.left+r.right)/2, y=(r.top+r.bottom)/2;
                const dx=x-cx, dy=y-cy; return dx*dx+dy*dy;
            }", new { el = handle, cx = center.x, cy = center.y });

                    if (score < best) { best = score; bestIdx = i; }
                }

                if (bestIdx >= 0)
                {
                    var target = strip.Nth(bestIdx);
                    var cls = await target.GetAttributeAsync("class") ?? "";
                    if (!cls.Contains("icona-selezionata", StringComparison.OrdinalIgnoreCase))
                    {
                        await target.ScrollIntoViewIfNeededAsync();
                        await target.ClickAsync(new() { Timeout = 1500 });
                        await page.WaitForTimeoutAsync(300);
                        cls = await target.GetAttributeAsync("class") ?? "";
                    }
                    return cls.Contains("icona-selezionata", StringComparison.OrdinalIgnoreCase);
                }
                return false;
            }
            catch { return false; }
        }



        // ===== ADD BELOW: helper — ensure Rugby Handicap macro is ON =====
        private static async Task EnsureRugbyHandicapViewAsync(IPage page)
        {
            var root = page.Locator("#primo-blocco-sport");

            var macro = root.Locator(
                "div.elemento-macro.elementoDropdown[data-id='a-831']"
            ).First;

            if (!await macro.IsVisibleAsync(new() { Timeout = 2000 }))
            {
                Console.WriteLine("[RUGBY][HCP] Handicap macro not found");
                return;
            }

            var cls = await macro.GetAttributeAsync("class") ?? "";
            if (!cls.Contains("icona-selezionata"))
            {
                await macro.ScrollIntoViewIfNeededAsync();
                await macro.ClickAsync(new() { Force = true });
                await page.WaitForTimeoutAsync(400);
            }

            Console.WriteLine("[RUGBY][HCP] Handicap macro active");
        }
        //===== ADD BELOW: helper — Rugby Handicap per row (inline + dropdown) =====

        // === NEW: Ice Hockey 3-phase extractor (1-X-2 → Handicap → Under/Over) ===
        // Click the "Under/Over" macro by class+label (no data-id dependency)
        // Click the exact "Under/Over" macro you showed (strict class + exact label)
        private static async Task<bool> ClickUnderOverExactAsync(IPage page)
        {
            // Close any open dropdowns first
            try
            {
                var openMenus = page.Locator(".dropdown-menu.show");
                if (await openMenus.CountAsync() > 0)
                {
                    await page.EvaluateAsync("() => document.body.click()");
                    await page.WaitForTimeoutAsync(120);
                }
            }
            catch { }

            // Candidates: EXACT class bundle you provided
            var baseSel = "div.bg-bianco.nero.bordo-tondo.elemento-macro.pointer.filter.Zprincipali.elementoDropdown";
            var candidates = page.Locator(baseSel).Filter(new() { HasNotTextString = "Antepost" });

            // Collect only those whose <p> text is EXACTLY "Under/Over" (no periods/partials)
            var validIdx = new List<int>();
            int n = 0; try { n = await candidates.CountAsync(); } catch { }
            for (int i = 0; i < n; i++)
            {
                string label = "";
                try { label = (await candidates.Nth(i).Locator("p").InnerTextAsync())?.Trim() ?? ""; } catch { }
                if (!string.Equals(label, "Under/Over", StringComparison.OrdinalIgnoreCase)) continue; // exact match only
                validIdx.Add(i);
            }

            // Fallback: if none found with exact label in that class bundle, try data-id a-606
            if (validIdx.Count == 0)
            {
                var byId = page.Locator("div.elemento-macro.elementoDropdown[data-id='a-606']").Filter(new() { HasNotTextString = "Antepost" });
                if (await byId.CountAsync() > 0) candidates = byId; else return false;
                n = await candidates.CountAsync();
                validIdx = Enumerable.Range(0, n).ToList();
            }

            // Pick the one closest to the odds grid center
            var center = await page.EvaluateAsync<(double x, double y)>(@"() => {
        const r = (document.querySelector('#primo-blocco-sport') || document.body).getBoundingClientRect();
        return {x:(r.left+r.right)/2, y:(r.top+r.bottom)/2};
    }");

            int bestIdx = -1; double best = double.PositiveInfinity;
            foreach (var i in validIdx)
            {
                var el = candidates.Nth(i);
                bool vis = false; try { vis = await el.IsVisibleAsync(new() { Timeout = 350 }); } catch { }
                if (!vis) continue;

                try
                {
                    var h = await el.ElementHandleAsync(); if (h is null) continue;
                    double d2 = await page.EvaluateAsync<double>(@"({el,cx,cy})=>{
                const r = el.getBoundingClientRect();
                const x=(r.left+r.right)/2, y=(r.top+r.bottom)/2;
                const dx=x-cx, dy=y-cy; return dx*dx+dy*dy;
            }", new { el = h, cx = center.x, cy = center.y });
                    if (d2 < best) { best = d2; bestIdx = i; }
                }
                catch { }
            }
            if (bestIdx < 0) return false;

            var target = candidates.Nth(bestIdx);

            // Already selected?
            try
            {
                var cls = await target.GetAttributeAsync("class") ?? "";
                if (cls.Contains("icona-selezionata", StringComparison.OrdinalIgnoreCase)) return true;
            }
            catch { }

            // Click + verify
            await target.ScrollIntoViewIfNeededAsync();
            await target.ClickAsync(new() { Timeout = 1500 });
            await page.WaitForTimeoutAsync(250);

            try
            {
                var cls2 = await target.GetAttributeAsync("class") ?? "";
                if (cls2.Contains("icona-selezionata", StringComparison.OrdinalIgnoreCase)) return true;
            }
            catch { }

            // Content verification: check for UNDER/OVER labels in the grid
            try
            {
                var grid = page.Locator("#primo-blocco-sport .gridInterernaQuotazioni");
                var hasU = await grid.Locator(".titoloQuotazione", new() { HasTextString = "UNDER" }).IsVisibleAsync(new() { Timeout = 300 });
                var hasO = await grid.Locator(".titoloQuotazione", new() { HasTextString = "OVER" }).IsVisibleAsync(new() { Timeout = 300 });
                return hasU || hasO;
            }
            catch { return false; }
        }



        // --- Soccer: O/U for the current row ---
        private static async Task EnrichSoccerOUAsync(
            IPage page, ILocator matchRow, Dictionary<string, Dictionary<string, string>> ou)
        {
            var row = matchRow.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First;

            // A) Inline O/U (selected line visible in grid)
            var inline = await ExtractInlineOUTotalsAsync(row);
            if (inline is { } gotInline)
            {
                var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (!string.IsNullOrWhiteSpace(gotInline.under)) sides["UNDER"] = gotInline.under.Trim();
                if (!string.IsNullOrWhiteSpace(gotInline.over)) sides["OVER"] = gotInline.over.Trim();

                var norm = NormalizeOUTotalLine(gotInline.line);
                if (!string.IsNullOrWhiteSpace(norm) && sides.Count > 0)
                    ou[norm] = sides;
            }

            // B) Dropdown O/U (if present) → collect all lines
            // Prefer a button that shows the selected O/U line; otherwise use the first dropdown
            var ouBtn = row.Locator("button.dropdown-toggle:has(span.uo-selezionato)");
            if (!await ouBtn.IsVisibleAsync(new() { Timeout = 400 }))
                ouBtn = row.Locator("button.dropdown-toggle").First;

            try
            {
                if (await ouBtn.IsVisibleAsync(new() { Timeout = 400 }))
                {
                    await ouBtn.ScrollIntoViewIfNeededAsync();
                    await ouBtn.ClickAsync(new() { Timeout = 1200 });

                    try
                    {
                        await page.WaitForSelectorAsync(".dropdown-menu.show",
                            new() { Timeout = 800, State = WaitForSelectorState.Visible });
                    }
                    catch { /* safe to continue */ }

                    var tuples = await ParseNearestOUTotalMenuAsync(page, ouBtn); // (raw, under, over)
                    foreach (var (raw, under, over) in tuples)
                    {
                        var line = NormalizeOUTotalLine(raw);
                        if (string.IsNullOrWhiteSpace(line)) continue;

                        var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        if (!string.IsNullOrWhiteSpace(under)) sides["UNDER"] = under.Trim();
                        if (!string.IsNullOrWhiteSpace(over)) sides["OVER"] = over.Trim();

                        if (sides.Count > 0) ou[line] = sides;
                    }
                }
            }
            catch { /* non-fatal */ }
            finally
            {
                try { await ouBtn.ClickAsync(new() { Timeout = 300, Force = true }); } catch { }
            }
        }


        // Select a macro by explicit data-id first, fall back to label text (nearest macro strip).
        private static async Task<bool> EnsureMacroByDataIdOrTextAsync(
            IPage page, string[] dataIds, string[] labels)
        {
            try
            {
                // close any open dropdowns that might block clicks
                try
                {
                    var openMenus = page.Locator(".dropdown-menu.show");
                    if (await openMenus.CountAsync() > 0)
                    {
                        await page.EvaluateAsync("() => document.body.click()");
                        await page.WaitForTimeoutAsync(100);
                    }
                }
                catch { }

                // try data-ids first
                foreach (var id in dataIds ?? Array.Empty<string>())
                {
                    try
                    {
                        var btn = page.Locator($"div.elemento-macro.elementoDropdown[data-id='{id}']");
                        if (await btn.IsVisibleAsync(new() { Timeout = 500 }))
                        {
                            var cls = await btn.GetAttributeAsync("class") ?? "";
                            if (cls.Contains("icona-selezionata", StringComparison.OrdinalIgnoreCase))
                                return true;

                            await btn.ScrollIntoViewIfNeededAsync();
                            await btn.ClickAsync(new() { Timeout = 1500 });
                            await page.WaitForTimeoutAsync(200);
                            return true;
                        }
                    }
                    catch { }
                }

                // fallback to any text match, nearest macro strip
                return await EnsureMacroByAnyTextAsync(page, labels);
            }
            catch { return false; }
        }


















        // Click the exact "T/T Handicap" macro (strict class + exact label), fallback to data-id a-1454
        private static async Task<bool> ClickHandicapExactAsync(IPage page)
        {
            // close any open dropdowns first
            try
            {
                var openMenus = page.Locator(".dropdown-menu.show");
                if (await openMenus.CountAsync() > 0)
                {
                    await page.EvaluateAsync("() => document.body.click()");
                    await page.WaitForTimeoutAsync(120);
                }
            }
            catch { }

            // your exact class bundle
            var baseSel = "div.bg-bianco.nero.bordo-tondo.elemento-macro.pointer.filter.Zprincipali.elementoDropdown";
            var candidates = page.Locator(baseSel).Filter(new() { HasNotTextString = "Antepost" });

            // keep ONLY exact p-text "T/T Handicap"
            var validIdx = new List<int>();
            int n = 0; try { n = await candidates.CountAsync(); } catch { }
            for (int i = 0; i < n; i++)
            {
                string label = "";
                try { label = (await candidates.Nth(i).Locator("p").InnerTextAsync())?.Trim() ?? ""; } catch { }
                if (!string.Equals(label, "T/T Handicap", StringComparison.OrdinalIgnoreCase)) continue;
                validIdx.Add(i);
            }

            // fallback to data-id if nothing matched the exact label
            if (validIdx.Count == 0)
            {
                var byId = page.Locator("div.elemento-macro.elementoDropdown[data-id='a-1454']").Filter(new() { HasNotTextString = "Antepost" });
                if (await byId.CountAsync() > 0) { candidates = byId; n = await candidates.CountAsync(); validIdx = Enumerable.Range(0, n).ToList(); }
                else return false;
            }

            // pick the candidate closest to the odds grid center
            var center = await page.EvaluateAsync<(double x, double y)>(@"() => {
        const r = (document.querySelector('#primo-blocco-sport') || document.body).getBoundingClientRect();
        return {x:(r.left+r.right)/2, y:(r.top+r.bottom)/2};
    }");

            int bestIdx = -1; double best = double.PositiveInfinity;
            foreach (var i in validIdx)
            {
                var el = candidates.Nth(i);
                bool vis = false; try { vis = await el.IsVisibleAsync(new() { Timeout = 350 }); } catch { }
                if (!vis) continue;

                try
                {
                    var h = await el.ElementHandleAsync(); if (h is null) continue;
                    double d2 = await page.EvaluateAsync<double>(@"({el,cx,cy})=>{
                const r = el.getBoundingClientRect();
                const x=(r.left+r.right)/2, y=(r.top+r.bottom)/2;
                const dx=x-cx, dy=y-cy; return dx*dx+dy*dy;
            }", new { el = h, cx = center.x, cy = center.y });
                    if (d2 < best) { best = d2; bestIdx = i; }
                }
                catch { }
            }
            if (bestIdx < 0) return false;

            var target = candidates.Nth(bestIdx);

            // already selected?
            try
            {
                var cls = await target.GetAttributeAsync("class") ?? "";
                if (cls.Contains("icona-selezionata", StringComparison.OrdinalIgnoreCase)) return true;
            }
            catch { }

            await target.ScrollIntoViewIfNeededAsync();
            await target.ClickAsync(new() { Timeout = 1500 });
            await page.WaitForTimeoutAsync(250);

            // verify by class…
            try
            {
                var cls2 = await target.GetAttributeAsync("class") ?? "";
                if (cls2.Contains("icona-selezionata", StringComparison.OrdinalIgnoreCase)) return true;
            }
            catch { }

            // …or by grid content (labels "1" and "2" next to a visible selected handicap line)
            try
            {
                var grid = page.Locator("#primo-blocco-sport .gridInterernaQuotazioni");
                var hasOne = await grid.Locator(".titoloQuotazione", new() { HasTextString = "1" }).IsVisibleAsync(new() { Timeout = 300 });
                var hasTwo = await grid.Locator(".titoloQuotazione", new() { HasTextString = "2" }).IsVisibleAsync(new() { Timeout = 300 });
                return hasOne || hasTwo;
            }
            catch { return false; }
        }
        // Normal Ice Hockey flow: (1) base 1-X-2, then (2) Under/Over, then (3) T/T Handicap

        // Robust: click a macro button by preferred data-ids or fallback texts.
        // Picks the closest visible macro to #primo-blocco-sport, retries with JS/mouse, and verifies selection.
        private static async Task<bool> EnsureMacroSelectedRobustAsync(
            IPage page,
            string[] preferredDataIds,          // e.g. new[] { "a-606" } for Under/Over
            string[] textFallbacks,             // e.g. new[] { "Under/Over", "U/O", "Totale Gol" }
            Func<Task<bool>>? verifyAfter = null,  // optional extra verifier (e.g. check UNDER/OVER labels visible)
            int maxAttempts = 3)
        {
            // Close any open dropdowns first (they can block clicks)
            try
            {
                var openMenus = page.Locator(".dropdown-menu.show");
                if (await openMenus.CountAsync() > 0)
                {
                    await page.EvaluateAsync("() => document.body.click()");
                    await page.WaitForTimeoutAsync(150);
                }
            }
            catch { }

            // Build candidate locator: data-id first, then text fallback
            var parts = new List<string>();
            if (preferredDataIds != null)
            {
                foreach (var id in preferredDataIds)
                    parts.Add($"div.elemento-macro.elementoDropdown[data-id='{id}']");
            }
            if (textFallbacks != null)
            {
                foreach (var t in textFallbacks)
                    parts.Add($"div.elemento-macro.elementoDropdown:has(p:has-text('{t}'))");
            }
            if (parts.Count == 0) return false;

            var candidates = page.Locator(string.Join(", ", parts));

            // Score by closeness to the odds container center
            var center = await page.EvaluateAsync<Dictionary<string, double>>(@"() => {
        const C = el => { const r = el.getBoundingClientRect(); return {x:(r.left+r.right)/2, y:(r.top+r.bottom)/2}; };
        const root = document.querySelector('#primo-blocco-sport') || document.body;
        const c = C(root);
        return {x:c.x, y:c.y};
    }");

            var indexToTry = -1;
            double best = double.PositiveInfinity;
            int n = 0; try { n = await candidates.CountAsync(); } catch { }
            for (int i = 0; i < n; i++)
            {
                var el = candidates.Nth(i);
                bool vis = false; try { vis = await el.IsVisibleAsync(new() { Timeout = 300 }); } catch { }
                if (!vis) continue;

                try
                {
                    var handle = await el.ElementHandleAsync();
                    if (handle is null) continue;
                    var score = await page.EvaluateAsync<double>(
                        @"({ el, cx, cy }) => {
                    const r = el.getBoundingClientRect();
                    const x = (r.left + r.right)/2, y = (r.top + r.bottom)/2;
                    const dx = x - cx, dy = y - cy;
                    return dx*dx + dy*dy;
                }", new { el = handle, cx = center["x"], cy = center["y"] });
                    if (score < best) { best = score; indexToTry = i; }
                }
                catch { }
            }
            if (indexToTry < 0) return false;

            var target = candidates.Nth(indexToTry);

            // If already selected, done
            try
            {
                var cls = await target.GetAttributeAsync("class") ?? "";
                if (cls.Contains("icona-selezionata", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            catch { }

            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                try
                {
                    // Normal click
                    await target.ScrollIntoViewIfNeededAsync();
                    await target.ClickAsync(new() { Timeout = 1500 });
                    await page.WaitForTimeoutAsync(250);
                }
                catch
                {
                    // JS click
                    try
                    {
                        var h = await target.ElementHandleAsync();
                        if (h != null)
                        {
                            await page.EvaluateAsync("(el) => el.click()", h);
                            await page.WaitForTimeoutAsync(250);
                        }
                    }
                    catch { }

                    // Mouse coordinate click
                    // Mouse coordinate click
                    try
                    {
                        var ok = await page.EvaluateAsync<bool>(@"(sel) => {
        const el = document.querySelector(sel);
        if (!el) return false;
        const r = el.getBoundingClientRect();
        (window.__tmpRect = r);
        return true;
    }", string.Join(", ", parts));

                        if (ok)
                        {
                            var r = await page.EvaluateAsync<Dictionary<string, double>>(
                                "() => { const r = window.__tmpRect; return { x:(r.left+r.right)/2, y:(r.top+r.bottom)/2 }; }");

                            // Cast doubles -> floats for Playwright mouse APIs
                            var x = Convert.ToSingle(r["x"]);
                            var y = Convert.ToSingle(r["y"]);

                            await page.Mouse.MoveAsync(x, y);
                            await page.Mouse.ClickAsync(x, y);
                            await page.WaitForTimeoutAsync(250);
                        }
                    }
                    catch { }

                }

                // Verify selection by class toggle
                try
                {
                    var cls2 = await target.GetAttributeAsync("class") ?? "";
                    bool selected = cls2.Contains("icona-selezionata", StringComparison.OrdinalIgnoreCase);

                    // Optional content-based verify (e.g. see UNDER/OVER labels appear)
                    if (verifyAfter != null)
                    {
                        try { selected = selected || await verifyAfter(); } catch { }
                    }

                    if (selected) return true;
                }
                catch { }
            }
            return false;
        }


        // ===== ADD: Robust macro clicker (by label text), skipping Antepost and picking the nearest visible bar =====
        private static async Task<bool> EnsureMacroByAnyTextAsync(IPage page, params string[] labels)
        {
            try
            {
                // 1) Close any open dropdown that might block clicks
                try
                {
                    var openMenus = page.Locator(".dropdown-menu.show");
                    if (await openMenus.CountAsync() > 0)
                    {
                        // click document body to close
                        await page.EvaluateAsync("() => document.body.click()");
                        await page.WaitForTimeoutAsync(120);
                    }
                }
                catch { }

                // 2) Find all visible macro buttons with any of the wanted labels (case-insensitive)
                //    We avoid Antepost (sometimes a separate macro strip) by filtering on text.
                var macroCandidates = page.Locator("div.elemento-macro.elementoDropdown:has(p)").Filter(new()
                {
                    HasNotTextString = "Antepost"
                });

                int n = 0; try { n = await macroCandidates.CountAsync(); } catch { }
                if (n == 0) return false;

                // Main odds container center (to pick nearest macro strip to the live grid)
                // Fallback to viewport center if container not found.
                var center = await page.EvaluateAsync<Dictionary<string, double>>(@"() => {
            const C = el => { const r = el.getBoundingClientRect(); return {x:(r.left+r.right)/2, y:(r.top+r.bottom)/2}; };
            const root = document.querySelector('#primo-blocco-sport') || document.body;
            const c = C(root);
            return {x:c.x, y:c.y};
        }");

                var targetIndex = -1;
                var bestScore = double.PositiveInfinity;

                for (int i = 0; i < n; i++)
                {
                    var macro = macroCandidates.Nth(i);

                    // Must be visible
                    bool vis = false; try { vis = await macro.IsVisibleAsync(new() { Timeout = 250 }); } catch { }
                    if (!vis) continue;

                    // Get label text and check if it contains any of the desired labels
                    string text = "";
                    try { text = (await macro.Locator("p").InnerTextAsync())?.Trim() ?? ""; } catch { }
                    if (string.IsNullOrWhiteSpace(text)) continue;

                    bool wanted = labels.Any(lbl => text.IndexOf(lbl, StringComparison.OrdinalIgnoreCase) >= 0);
                    if (!wanted) continue;

                    // Score by proximity to the center of the main grid
                    var handle = await macro.ElementHandleAsync();
                    if (handle is null) continue;

                    double score = await page.EvaluateAsync<double>(
                        @"({ el, cx, cy }) => {
        const r = el.getBoundingClientRect();
        const x = (r.left + r.right) / 2, y = (r.top + r.bottom) / 2;
        const dx = x - cx, dy = y - cy;
        return dx * dx + dy * dy;
    }",
                        new { el = handle, cx = center["x"], cy = center["y"] }
                    );


                    if (score < bestScore)
                    {
                        bestScore = score;
                        targetIndex = i;
                    }
                }

                if (targetIndex < 0) return false;

                var target = macroCandidates.Nth(targetIndex);

                // Already selected?
                try
                {
                    var cls = await target.GetAttributeAsync("class") ?? "";
                    if (cls.IndexOf("icona-selezionata", StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                }
                catch { }

                await target.ScrollIntoViewIfNeededAsync();
                await target.ClickAsync(new() { Timeout = 1500 });
                await page.WaitForTimeoutAsync(250);

                // Verify selected
                try
                {
                    var cls2 = await target.GetAttributeAsync("class") ?? "";
                    return cls2.IndexOf("icona-selezionata", StringComparison.OrdinalIgnoreCase) >= 0;
                }
                catch { return true; }
            }
            catch { return false; }
        }


        private static async Task DebugLogOuMacrosAsync(IPage page)
        {
            try
            {
                var macros = page.Locator("div.elemento-macro.elementoDropdown:has(p)").Filter(new() { HasNotTextString = "Antepost" });
                int n = 0; try { n = await macros.CountAsync(); } catch { }
                Console.WriteLine($"[DBG] macro count: {n}");
                for (int i = 0; i < n; i++)
                {
                    var el = macros.Nth(i);
                    string text = ""; string dataId = ""; string cls = "";
                    try { text = (await el.Locator("p").InnerTextAsync())?.Trim() ?? ""; } catch { }
                    try { dataId = await el.GetAttributeAsync("data-id") ?? ""; } catch { }
                    try { cls = await el.GetAttributeAsync("class") ?? ""; } catch { }
                    Console.WriteLine($"[DBG] macro[{i}] id={dataId} text='{text}' selected={(cls.Contains("icona-selezionata") ? "Y" : "N")}");
                }
            }
            catch (Exception ex) { Console.WriteLine("[DBG] macro scan err: " + ex.Message); }
        }


        // Hard-select the Under/Over macro for Domusbet (data-id a-606) with aggressive fallbacks.
        private static async Task<bool> EnsureOUMacroStrictAsync(IPage page)
        {
            try
            {
                // 0) Close any open dropdowns blocking clicks
                try
                {
                    var openMenus = page.Locator(".dropdown-menu.show");
                    if (await openMenus.CountAsync() > 0)
                    {
                        await page.EvaluateAsync("() => document.body.click()");
                        await page.WaitForTimeoutAsync(150);
                    }
                }
                catch { }

                // 1) Define a robust candidate set:
                //    - preferred data-id (historically a-606)
                //    - text fallbacks seen on Domusbet: "Under/Over", "U/O", "Totale Gol"
                //    - skip "Antepost"
                var candidates = page.Locator(
                    "div.elemento-macro.elementoDropdown[data-id='a-606'], " +
                    "div.elemento-macro.elementoDropdown:has(p:has-text('Under/Over')), " +
                    "div.elemento-macro.elementoDropdown:has(p:has-text('U/O')), " +
                    "div.elemento-macro.elementoDropdown:has(p:has-text('Totale Gol'))"
                ).Filter(new() { HasNotTextString = "Antepost" });

                // 2) If nothing matched (DOM change?), fallback to all macros and pick one with any 'Under' or 'Totale'/'Gol' text
                int n = 0; try { n = await candidates.CountAsync(); } catch { }
                if (n == 0)
                {
                    var allMacros = page.Locator("div.elemento-macro.elementoDropdown:has(p)").Filter(new() { HasNotTextString = "Antepost" });
                    int m = 0; try { m = await allMacros.CountAsync(); } catch { }
                    var idxs = new List<int>();
                    for (int i = 0; i < m; i++)
                    {
                        string t = "";
                        try { t = (await allMacros.Nth(i).Locator("p").InnerTextAsync())?.Trim() ?? ""; } catch { }
                        if (string.IsNullOrWhiteSpace(t)) continue;
                        var T = t.ToUpperInvariant();
                        if (T.Contains("UNDER/OVER") || T.Contains("U/O") || (T.Contains("TOTALE") && T.Contains("GOL")))
                            idxs.Add(i);
                    }
                    if (idxs.Count == 0) return false;
                    // Rebuild candidates from those matches
                    candidates = page.Locator(string.Join(", ", idxs.Select(i => $"div.elemento-macro.elementoDropdown:has(p):nth-of-type({i + 1})")));
                    n = idxs.Count;
                }

                // 3) Pick the candidate macro closest to the center of the odds container
                var center = await page.EvaluateAsync<Dictionary<string, double>>(@"() => {
            const C = el => { const r = el.getBoundingClientRect(); return {x:(r.left+r.right)/2, y:(r.top+r.bottom)/2}; };
            const root = document.querySelector('#primo-blocco-sport') || document.body;
            return C(root);
        }");

                int bestIdx = -1; double best = double.PositiveInfinity;
                for (int i = 0; i < n; i++)
                {
                    var el = candidates.Nth(i);
                    bool vis = false; try { vis = await el.IsVisibleAsync(new() { Timeout = 350 }); } catch { }
                    if (!vis) continue;

                    try
                    {
                        var h = await el.ElementHandleAsync(); if (h is null) continue;
                        double d2 = await page.EvaluateAsync<double>(@"({el,cx,cy})=>{
                    const r = el.getBoundingClientRect();
                    const x=(r.left+r.right)/2, y=(r.top+r.bottom)/2;
                    const dx=x-cx, dy=y-cy; return dx*dx+dy*dy;
                }", new { el = h, cx = center["x"], cy = center["y"] });
                        if (d2 < best) { best = d2; bestIdx = i; }
                    }
                    catch { }
                }
                if (bestIdx < 0) return false;

                var target = candidates.Nth(bestIdx);

                // 4) If already selected, done
                try
                {
                    var cls = await target.GetAttributeAsync("class") ?? "";
                    if (cls.IndexOf("icona-selezionata", StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                }
                catch { }

                // 5) Scroll macro strip fully into view (the container can be sticky)
                try
                {
                    await target.ScrollIntoViewIfNeededAsync();
                    // Nudge viewport slightly above in case sticky header covers it
                    await page.EvaluateAsync(@"(el) => {
                const r = el.getBoundingClientRect();
                window.scrollBy(0, Math.max(0, r.top - 120));
            }", await target.ElementHandleAsync());
                    await page.WaitForTimeoutAsync(120);
                }
                catch { }

                // 6) Try normal click → JS click → coordinate click, verifying after each
                for (int attempt = 1; attempt <= 3; attempt++)
                {
                    try
                    {
                        if (attempt == 1)
                        {
                            await target.ClickAsync(new() { Timeout = 1500 });
                        }
                        else if (attempt == 2)
                        {
                            var h = await target.ElementHandleAsync();
                            if (h != null) await h.EvaluateAsync("el => el.click()");
                        }
                        else
                        {
                            var box = await target.BoundingBoxAsync();
                            if (box != null)
                            {
                                await page.Mouse.MoveAsync(box.X + box.Width / 2, box.Y + box.Height / 2);
                                await page.Mouse.DownAsync();
                                await page.Mouse.UpAsync();
                            }
                        }

                        await page.WaitForTimeoutAsync(250);

                        // 7) Verify by class or by grid content (UNDER/OVER present)
                        bool selected = false;
                        try
                        {
                            var cls2 = await target.GetAttributeAsync("class") ?? "";
                            selected = cls2.IndexOf("icona-selezionata", StringComparison.OrdinalIgnoreCase) >= 0;
                        }
                        catch { }

                        if (!selected)
                        {
                            try
                            {
                                var grid = page.Locator("#primo-blocco-sport .gridInterernaQuotazioni");
                                var hasU = await grid.Locator(".titoloQuotazione", new() { HasTextString = "UNDER" }).IsVisibleAsync(new() { Timeout = 300 });
                                var hasO = await grid.Locator(".titoloQuotazione", new() { HasTextString = "OVER" }).IsVisibleAsync(new() { Timeout = 300 });
                                selected = hasU || hasO;
                            }
                            catch { }
                        }

                        if (selected) return true;
                    }
                    catch { /* try next escalation */ }

                    await page.WaitForTimeoutAsync(150);
                }

                return false;
            }
            catch { return false; }
        }



        private static async Task<List<MatchData>> ExtractOddsAsync(IPage page)
        {
            int validMatchCount = 0;

            Console.WriteLine("Extracting odds...");

            var matchesList = new List<MatchData>();

            // ✅ WAIT until fixtures actually appear
            try
            {
                await page.WaitForSelectorAsync(
             ".tabellaQuoteSquadre p.font-weight-bold",
             new() { Timeout = 8000 }
         );

            }
            catch
            {
                Console.WriteLine("⚠ No fixtures loaded in this league. Returning empty list.");
                return matchesList;
            }

            // ✅ Now fixtures exist, safe to count
            var matchContainers = page.Locator(".tabellaQuoteSquadre");
            int matchCount = await matchContainers.CountAsync();

            Console.WriteLine($"✅ Fixtures detected: {matchCount}");




            for (int i = 0; i < matchCount; i++)
            {
                var match = matchContainers.Nth(i);

                // Scroll into view
                try
                {
                    await page.EvaluateAsync(@"(index) => {
                const container = document.querySelector('#primo-blocco-sport');
                const matches = container?.querySelectorAll('.tabellaQuoteSquadre');
                if (matches && matches[index]) {
                    matches[index].scrollIntoView({behavior: 'instant', block: 'center'});
                }
            }", i);
                    await page.WaitForTimeoutAsync(250);
                }
                catch
                {
                    Console.WriteLine($"⚠ Could not scroll match {i}, continuing...");
                }

                // TEAMS
                string teamNames = "Unknown Teams";
                var teams = new List<string>();
                try
                {
                    var bolds = await match.Locator("p.font-weight-bold").AllInnerTextsAsync();
                    foreach (var t in bolds)
                    {
                        var cleaned = (t ?? "").Replace('\u00A0', ' ').Trim();
                        if (string.IsNullOrWhiteSpace(cleaned)) continue;
                        var norm = Regex.Replace(cleaned, @"\s+", " ");
                        if (norm.Equals("vs", StringComparison.OrdinalIgnoreCase)) continue;
                        teams.Add(norm);
                        if (teams.Count == 2) break;
                    }
                }
                catch { }

                if (teams.Count < 2)
                {
                    try
                    {
                        var a = match.Locator("a");
                        if (await a.CountAsync() > 0)
                        {
                            var href = await a.First.GetAttributeAsync("href");
                            if (!string.IsNullOrWhiteSpace(href))
                            {
                                var last = (href.Split('/').LastOrDefault() ?? "").Replace("-", " ");
                                var parts = Regex.Split(last, @"\b(vs?|–|—)\b", RegexOptions.IgnoreCase)
                                                 .Select(p => Regex.Replace(p.Trim(), @"\s+", " "))
                                                 .Where(p => !string.IsNullOrWhiteSpace(p) && !Regex.IsMatch(p, @"^(vs?|–|—)$", RegexOptions.IgnoreCase))
                                                 .ToList();
                                if (parts.Count >= 2)
                                    teams = new List<string> { parts[0], parts[1] };
                            }
                        }
                    }
                    catch { }
                }

                if (teams.Count != 2) continue;

                teamNames = $"{teams[0]} vs {teams[1]}";
                validMatchCount++;
                Console.WriteLine($"\nProcessing match: {teamNames}");

                // SPORT DETECTION
                // NOTE: revert to Domus-style odds dictionary (default comparer)
                var odds = new Dictionary<string, string>();



                // BASE GRID ODDS (Marathon logic, but flattened to Domus Odds)
                try
                {
                    var rowForOdds = match.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First;

                    var cells = rowForOdds.Locator(
                        "div.gridInterernaQuotazioni .contenitoreSingolaQuota, " +
                        "div.tabellaQuoteNew .contenitoreSingolaQuota, " +
                        ".gridInterernaQuotazioni .contenitoreSingolaQuota, " +
                        ".tabellaQuoteNew .contenitoreSingolaQuota"
                    );

                    int cCount = await cells.CountAsync();
                    if (cCount > 0)
                    {
                        for (int j = 0; j < cCount; j++)
                        {
                            var cell = cells.Nth(j);
                            try
                            {
                                string label = (await cell.Locator(".titoloQuotazione").InnerTextAsync()).Trim();
                                string value = (await cell.Locator(".tipoQuotazione_1").InnerTextAsync()).Trim();
                                if (string.IsNullOrWhiteSpace(label) || string.IsNullOrWhiteSpace(value)) continue;

                                odds[label] = value;


                            }
                            catch { }
                        }
                    }


                    matchesList.Add(new MatchData
                    {
                        Teams = teamNames,
                        Row = match,
                        Odds = new Dictionary<string, string>(odds),
                        TTPlusHandicap = new Dictionary<string, Dictionary<string, string>>(),
                        OUTotals = new Dictionary<string, Dictionary<string, string>>()
                    });

                }
                catch { }
            }
            return matchesList;

        }

        // Ensure Rugby grid shows 1-X-2 (Esito Finale) before scraping base odds
        private static async Task EnsureRugbyOneXTwoViewAsync(IPage page)
        {
            try
            {
                // Candidates that typically switch to 1X2
                var macros = page.Locator(
                    "div.elemento-macro.elementoDropdown:has(p:has-text('1X2')), " +
                    "div.elemento-macro.elementoDropdown:has(p:has-text('Esito Finale')), " +
                    "div.elemento-macro.elementoDropdown:has(p:has-text('1 X 2'))"
                );

                int count = 0; try { count = await macros.CountAsync(); } catch { }
                for (int i = 0; i < count; i++)
                {
                    var m = macros.Nth(i);
                    var cls = await m.GetAttributeAsync("class") ?? "";
                    var isSelected = cls.IndexOf("icona-selezionata", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!isSelected && await m.IsVisibleAsync(new() { Timeout = 400 }))
                    {
                        await m.ScrollIntoViewIfNeededAsync();
                        await m.ClickAsync(new() { Timeout = 1200 });
                        await page.WaitForTimeoutAsync(250);
                    }
                }
            }
            catch { /* non-fatal */ }
        }


        // --- Rugby: collect only O/U for the current row ---

        // --- Tennis: Handicap (1/2) for current row ---

        // --- Tennis: O/U for current row ---
        // ===== REPLACE ENTIRE METHOD: EnrichTennisOUInRowAsync(...) =====
        private static async Task EnrichTennisOUInRowAsync(IPage page, ILocator matchRow, Dictionary<string, Dictionary<string, string>> ou)
        {
            await EnsureMacroByAnyTextAsync(page, "Under/Over", "U/O", "Totale Giochi", "Totale Set");

            var row = matchRow.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First;

            var inline = await ExtractInlineOUTotalsAsync(row);
            if (inline is { } got)
            {
                var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (!string.IsNullOrWhiteSpace(got.under)) sides["UNDER"] = got.under;
                if (!string.IsNullOrWhiteSpace(got.over)) sides["OVER"] = got.over;
                if (sides.Count > 0) ou[NormalizeOUTotalLine(got.line)] = sides;
            }

            var ouBtn = row.Locator("button.dropdown-toggle:has(span.uo-selezionato)");
            if (!await ouBtn.IsVisibleAsync(new() { Timeout = 400 }))
                ouBtn = row.Locator("button.dropdown-toggle").First;

            try
            {
                if (await ouBtn.IsVisibleAsync(new() { Timeout = 400 }))
                {
                    await ouBtn.ClickAsync(new() { Timeout = 1200 });
                    try { await page.WaitForSelectorAsync(".dropdown-menu.show", new() { Timeout = 800, State = WaitForSelectorState.Visible }); } catch { }

                    var tuples = await ParseNearestOUTotalMenuAsync(page, ouBtn);
                    foreach (var (raw, under, over) in tuples)
                    {
                        var line = NormalizeOUTotalLine(raw);
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        if (!string.IsNullOrWhiteSpace(under)) sides["UNDER"] = under.Trim();
                        if (!string.IsNullOrWhiteSpace(over)) sides["OVER"] = over.Trim();
                        if (sides.Count > 0) ou[line] = sides;
                    }
                }
            }
            catch { }
            finally { try { await ouBtn.ClickAsync(new() { Timeout = 300, Force = true }); } catch { } }
        }

        // ===== REPLACE ENTIRE METHOD: EnrichTennisHandicapInRowAsync(...) =====
        private static async Task EnrichTennisHandicapInRowAsync(IPage page, ILocator matchRow, Dictionary<string, Dictionary<string, string>> hcp)
        {
            await EnsureMacroByAnyTextAsync(page, "Handicap", "T/T Handicap", "Giochi Handicap", "Set Handicap");

            var row = matchRow.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First;

            // Inline
            var inline = await ExtractInlineHcpNoDropdownAsync(row);
            if (inline is { } h)
            {
                var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (!string.IsNullOrWhiteSpace(h.one)) sides["1"] = h.one;
                if (!string.IsNullOrWhiteSpace(h.two)) sides["2"] = h.two;
                if (sides.Count > 0) hcp[h.line] = sides;
            }

            // Dropdown (first visible)
            var buttons = row.Locator("button.dropdown-toggle");
            int btnCount = 0; try { btnCount = await buttons.CountAsync(); } catch { }
            for (int b = 0; b < btnCount; b++)
            {
                var btn = buttons.Nth(b);
                try
                {
                    if (!await btn.IsVisibleAsync(new() { Timeout = 400 })) continue;
                    await btn.ClickAsync(new() { Timeout = 1200 });
                    try { await page.WaitForSelectorAsync(".dropdown-menu.show", new() { Timeout = 800, State = WaitForSelectorState.Visible }); } catch { }

                    var tuples = await ParseNearestTTMenuAsync(page, btn);
                    foreach (var (raw, one, two) in tuples)
                    {
                        var line = NormalizeHcpLine(raw);
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        if (!string.IsNullOrWhiteSpace(one)) sides["1"] = one.Trim();
                        if (!string.IsNullOrWhiteSpace(two)) sides["2"] = two.Trim();
                        if (sides.Count > 0) hcp[line] = sides;
                    }
                    break;
                }
                catch { }
                finally { try { await btn.ClickAsync(new() { Timeout = 300, Force = true }); } catch { } }
            }
        }


        // --- American Football: Handicap (1/2) for current row ---

        // --- American Football: O/U for current row ---
        // ===== REPLACE ENTIRE METHOD: EnrichAmericanFootballOUInRowAsync(...) =====
        private static async Task EnrichAmericanFootballOUInRowAsync(IPage page, ILocator matchRow, Dictionary<string, Dictionary<string, string>> ou)
        {
            await EnsureMacroByAnyTextAsync(page, "Under/Over", "U/O", "Totale Punti");

            var row = matchRow.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First;

            var inline = await ExtractInlineOUTotalsAsync(row);
            if (inline is { } got)
            {
                var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (!string.IsNullOrWhiteSpace(got.under)) sides["UNDER"] = got.under;
                if (!string.IsNullOrWhiteSpace(got.over)) sides["OVER"] = got.over;
                if (sides.Count > 0) ou[NormalizeOUTotalLine(got.line)] = sides;
            }

            var ouBtn = row.Locator("button.dropdown-toggle:has(span.uo-selezionato)");
            if (!await ouBtn.IsVisibleAsync(new() { Timeout = 400 }))
                ouBtn = row.Locator("button.dropdown-toggle").First;

            try
            {
                if (await ouBtn.IsVisibleAsync(new() { Timeout = 400 }))
                {
                    await ouBtn.ClickAsync(new() { Timeout = 1200 });
                    try { await page.WaitForSelectorAsync(".dropdown-menu.show", new() { Timeout = 800, State = WaitForSelectorState.Visible }); } catch { }
                    var tuples = await ParseNearestOUTotalMenuAsync(page, ouBtn);
                    foreach (var (raw, under, over) in tuples)
                    {
                        var line = NormalizeOUTotalLine(raw);
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        if (!string.IsNullOrWhiteSpace(under)) sides["UNDER"] = under.Trim();
                        if (!string.IsNullOrWhiteSpace(over)) sides["OVER"] = over.Trim();
                        if (sides.Count > 0) ou[line] = sides;
                    }
                }
            }
            catch { }
            finally { try { await ouBtn.ClickAsync(new() { Timeout = 300, Force = true }); } catch { } }
        }

        // ===== REPLACE ENTIRE METHOD: EnrichAmericanFootballHandicapInRowAsync(...) =====
        private static async Task EnrichAmericanFootballHandicapInRowAsync(IPage page, ILocator matchRow, Dictionary<string, Dictionary<string, string>> hcp)
        {
            await EnsureMacroByAnyTextAsync(page, "Handicap", "T/T Handicap", "Spread");

            var row = matchRow.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First;

            var inline = await ExtractInlineHcpNoDropdownAsync(row);
            if (inline is { } h)
            {
                var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (!string.IsNullOrWhiteSpace(h.one)) sides["1"] = h.one;
                if (!string.IsNullOrWhiteSpace(h.two)) sides["2"] = h.two;
                if (sides.Count > 0) hcp[h.line] = sides;
            }

            var buttons = row.Locator("button.dropdown-toggle");
            int btnCount = 0; try { btnCount = await buttons.CountAsync(); } catch { }
            for (int b = 0; b < btnCount; b++)
            {
                var btn = buttons.Nth(b);
                try
                {
                    if (!await btn.IsVisibleAsync(new() { Timeout = 400 })) continue;
                    await btn.ClickAsync(new() { Timeout = 1200 });
                    try { await page.WaitForSelectorAsync(".dropdown-menu.show", new() { Timeout = 800, State = WaitForSelectorState.Visible }); } catch { }

                    var tuples = await ParseNearestTTMenuAsync(page, btn); // (raw, 1, 2)
                    foreach (var (raw, one, two) in tuples)
                    {
                        var line = NormalizeHcpLine(raw);
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        if (!string.IsNullOrWhiteSpace(one)) sides["1"] = one.Trim();
                        if (!string.IsNullOrWhiteSpace(two)) sides["2"] = two.Trim();
                        if (sides.Count > 0) hcp[line] = sides;
                    }
                    break; // one dropdown per row is enough
                }
                catch { }
                finally { try { await btn.ClickAsync(new() { Timeout = 300, Force = true }); } catch { } }
            }
        }

        // --- Baseball: Handicap (1/2) for current row ---
        private static async Task EnrichBaseballHandicapInRowAsync(IPage page, ILocator matchRow, Dictionary<string, Dictionary<string, string>> hcp)
        {
            var row = matchRow.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First;

            // Inline
            var inline = await ExtractInlineHcpNoDropdownAsync(row);
            if (inline is { } h)
            {
                var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (!string.IsNullOrWhiteSpace(h.one)) sides["1"] = h.one;
                if (!string.IsNullOrWhiteSpace(h.two)) sides["2"] = h.two;
                if (sides.Count > 0) hcp[h.line] = sides;
            }

            // Dropdown (first visible)
            var buttons = row.Locator("button.dropdown-toggle");
            int btnCount = 0; try { btnCount = await buttons.CountAsync(); } catch { }
            for (int b = 0; b < btnCount; b++)
            {
                var btn = buttons.Nth(b);
                try
                {
                    if (!await btn.IsVisibleAsync(new() { Timeout = 400 })) continue;
                    await btn.ClickAsync(new() { Timeout = 1200 });
                    try { await page.WaitForSelectorAsync(".dropdown-menu.show", new() { Timeout = 800, State = WaitForSelectorState.Visible }); } catch { }

                    var tuples = await ParseNearestTTMenuAsync(page, btn);
                    foreach (var (raw, one, two) in tuples)
                    {
                        var line = NormalizeHcpLine(raw);
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        if (!string.IsNullOrWhiteSpace(one)) sides["1"] = one.Trim();
                        if (!string.IsNullOrWhiteSpace(two)) sides["2"] = two.Trim();
                        if (sides.Count > 0) hcp[line] = sides;
                    }
                    break;
                }
                catch { }
                finally { try { await btn.ClickAsync(new() { Timeout = 300, Force = true }); } catch { } }
            }
        }

        // --- Ice Hockey: O/U for current row ---
        // ===== REPLACE ENTIRE METHOD: EnrichIceHockeyOUInRowAsync(...) =====
        // --- Ice Hockey: O/U for current row ---
        // Enforces the "Under/Over" macro ONLY for Ice Hockey, then grabs inline + dropdown totals.
        // --- Ice Hockey: O/U for current row ---
        // REPLACE ENTIRE METHOD
        // --- Ice Hockey: O/U for current row ---
        private static async Task EnrichIceHockeyOUInRowAsync(
            IPage page, ILocator matchRow, Dictionary<string, Dictionary<string, string>> ou)
        {
            // ✅ Force-select the O/U macro before reading odds
            var ok = await EnsureMacroSelectedRobustAsync(
                page,
                preferredDataIds: new[] { "a-606" },                   // Under/Over
                textFallbacks: new[] { "Under/Over", "U/O", "Totale Gol" },
                verifyAfter: async () =>
                {
                    // Light content verification: does the visible grid show UNDER/OVER labels?
                    try
                    {
                        var grid = page.Locator("#primo-blocco-sport .gridInterernaQuotazioni");
                        // If either UNDER or OVER text is present in any visible cell, we consider it selected
                        var under = grid.Locator(".titoloQuotazione", new() { HasTextString = "UNDER" });
                        var over = grid.Locator(".titoloQuotazione", new() { HasTextString = "OVER" });
                        bool u = await under.IsVisibleAsync(new() { Timeout = 300 });
                        bool o = await over.IsVisibleAsync(new() { Timeout = 300 });
                        return u || o;
                    }
                    catch { return false; }
                }
            );

            if (!ok)
            {
                Console.WriteLine("⚠ Could not select Under/Over header — continuing, but O/U may be empty.");
            }

            // (unchanged) now read inline and dropdown O/U from THIS row
            var row = matchRow.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First;

            var inline = await ExtractInlineOUTotalsAsync(row);
            if (inline is { } got)
            {
                var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (!string.IsNullOrWhiteSpace(got.under)) sides["UNDER"] = got.under;
                if (!string.IsNullOrWhiteSpace(got.over)) sides["OVER"] = got.over;
                if (sides.Count > 0) ou[NormalizeOUTotalLine(got.line)] = sides;
            }

            var btn = row.Locator(".gridInterernaQuotazioni button.dropdown-toggle:not(.dropdown-toggle-no-arrow)").First;
            try
            {
                if (await btn.IsVisibleAsync(new() { Timeout = 400 }))
                {
                    await btn.ClickAsync(new() { Timeout = 1200 });
                    try { await page.WaitForSelectorAsync(".dropdown-menu.show", new() { Timeout = 800, State = WaitForSelectorState.Visible }); } catch { }
                    var tuples = await ParseNearestOUTotalMenuAsync(page, btn);
                    foreach (var (raw, under, over) in tuples)
                    {
                        var line = NormalizeOUTotalLine(raw);
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        if (!string.IsNullOrWhiteSpace(under)) sides["UNDER"] = under.Trim();
                        if (!string.IsNullOrWhiteSpace(over)) sides["OVER"] = over.Trim();
                        if (sides.Count > 0) ou[line] = sides;
                    }
                }
            }
            catch { }
            finally { try { await btn.ClickAsync(new() { Timeout = 300, Force = true }); } catch { } }
        }

        // --- Ice Hockey: Handicap (1/2) for current row ---
        // ===== REPLACE ENTIRE METHOD: EnrichIceHockeyHandicapInRowAsync(...) =====
        // --- Ice Hockey: Handicap (1/2) for current row ---
        // Enforces the Handicap macro ONLY for Ice Hockey, then grabs inline + dropdown 1/2 handicap lines.
        // --- Ice Hockey: Handicap (1/2) for current row ---
        // REPLACE ENTIRE METHOD
        private static async Task EnrichIceHockeyHandicapInRowAsync(
            IPage page, ILocator matchRow, Dictionary<string, Dictionary<string, string>> hcp)
        {
            // 1) Force the macro strip to T/T Handicap: use data-id first, then text fallback
            var selected = await EnsureMacroByDataIdOrTextAsync(
                page,
                new[] { "a-1454" },                   // T/T Handicap data-id
                new[] { "T/T Handicap", "Handicap" }  // text fallbacks
            );
            await page.WaitForTimeoutAsync(200);

            // 2) Resolve the row's visible grid container
            var row = matchRow.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First;

            // 3) Inline selected handicap (when a fixed line is shown without arrow)
            var inline = await ExtractInlineHcpNoDropdownAsync(row);
            if (inline is { } h)
            {
                var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (!string.IsNullOrWhiteSpace(h.one)) sides["1"] = h.one.Trim();
                if (!string.IsNullOrWhiteSpace(h.two)) sides["2"] = h.two.Trim();
                if (sides.Count > 0)
                {
                    var line = NormalizeHcpLine(h.line);
                    if (!string.IsNullOrWhiteSpace(line))
                        hcp[line] = sides;
                }
            }

            // 4) Also parse the nearest dropdown menu and capture ALL handicap lines
            var buttons = row.Locator("button.dropdown-toggle");
            int btnCount = 0; try { btnCount = await buttons.CountAsync(); } catch { }

            for (int b = 0; b < btnCount; b++)
            {
                var btn = buttons.Nth(b);
                try
                {
                    if (!await btn.IsVisibleAsync(new() { Timeout = 400 })) continue;

                    await btn.ScrollIntoViewIfNeededAsync();
                    await btn.ClickAsync(new() { Timeout = 1500 });
                    try
                    {
                        await page.WaitForSelectorAsync(
                            ".dropdown-menu.show",
                            new() { Timeout = 900, State = WaitForSelectorState.Visible }
                        );
                    }
                    catch { /* keep going */ }

                    var tuples = await ParseNearestTTMenuAsync(page, btn); // (rawLine, 1, 2)
                    foreach (var (raw, one, two) in tuples)
                    {
                        var line = NormalizeHcpLine(raw);
                        if (string.IsNullOrWhiteSpace(line)) continue;

                        var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        if (!string.IsNullOrWhiteSpace(one)) sides["1"] = one.Trim();
                        if (!string.IsNullOrWhiteSpace(two)) sides["2"] = two.Trim();

                        if (sides.Count > 0) hcp[line] = sides;
                    }

                    // one dropdown per row is usually enough
                    break;
                }
                catch { /* non-fatal */ }
                finally
                {
                    try { await btn.ClickAsync(new() { Timeout = 300, Force = true }); } catch { }
                }
            }

            // 5) Retry path if nothing captured and selection likely failed
            if (hcp.Count == 0 && !selected)
            {
                await EnsureMacroByDataIdOrTextAsync(page, Array.Empty<string>(), new[] { "T/T Handicap", "Handicap" });
                await page.WaitForTimeoutAsync(150);
                inline = await ExtractInlineHcpNoDropdownAsync(row);
                if (inline is { } r2)
                {
                    var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    if (!string.IsNullOrWhiteSpace(r2.one)) sides["1"] = r2.one.Trim();
                    if (!string.IsNullOrWhiteSpace(r2.two)) sides["2"] = r2.two.Trim();
                    var line = NormalizeHcpLine(r2.line);
                    if (!string.IsNullOrWhiteSpace(line) && sides.Count > 0)
                        hcp[line] = sides;
                }
            }
        }


        // Extract inline selected O/U line and its UNDER/OVER odds from the visible row

        // Extract inline selected Handicap (no dropdown arrow) for current row

        private static async Task HandleRandomPopup(IPage page)
        {
            try
            {
                var overlay = page.Locator(".kumulos-background-mask").First;
                var prompt = page.Locator(".kumulos-prompt").First;

                bool overlayVisible = false;
                bool promptVisible = false;

                try { overlayVisible = await overlay.IsVisibleAsync(new() { Timeout = 500 }); } catch { }
                try { promptVisible = await prompt.IsVisibleAsync(new() { Timeout = 500 }); } catch { }

                if (!overlayVisible && !promptVisible)
                    return;

                Console.WriteLine("Popup detected. Attempting to dismiss...");

                var dismissButton = page.GetByText("Non ora");
                if (await dismissButton.IsVisibleAsync(new() { Timeout = 500 }))
                {
                    await dismissButton.ClickAsync(new() { Force = true });
                    Console.WriteLine("Clicked 'Non ora' dismiss button.");
                }
                else
                {
                    var promptButton = prompt.Locator("button").First;
                    if (await promptButton.IsVisibleAsync(new() { Timeout = 500 }))
                    {
                        await promptButton.ClickAsync(new() { Force = true });
                        Console.WriteLine("Clicked popup button.");
                    }
                    else if (overlayVisible)
                    {
                        Console.WriteLine("No dismiss button found. Clicking overlay...");
                        await overlay.ClickAsync(new() { Force = true });
                    }
                }

                await page.WaitForTimeoutAsync(500);
                Console.WriteLine("Popup dismissed or ignored. Continuing...");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Popup handler error: {ex.Message} (continuing anyway)");
            }
        }
    }
}
