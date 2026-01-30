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
    public static class DomusScraper
    {
        // === DB POSTING (mirror Eurobet) ===
        private static readonly HttpClient _http = new(new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        })
        {
            Timeout = TimeSpan.FromSeconds(25)
        };

        private const string POST_ENDPOINT = "https://www.hh24tech.com/connector/index.php";

        private static async Task<(bool ok, string? body)> PostJsonWithRetryAsync<T>(
            string url, T payload, int maxAttempts = 4)
        {
            // --- SAFETY-NET: ensure ISO-8601 UTC is present on ALL payloads ---
if (payload is Dictionary<string, object> map)
{
    map["scraped_at_utc"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
}

            var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions
            {
                DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // keep "+" in keys like "1 2 + Handicap"
                WriteIndented = false
            });

            Exception? lastEx = null;

            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                try
                {
                    using var content = new StringContent(json, Encoding.UTF8, "application/json");
                    using var resp = await _http.PostAsync(url, content);
                    var respBody = await resp.Content.ReadAsStringAsync();

                    if ((int)resp.StatusCode >= 200 && (int)resp.StatusCode < 300)
                        return (true, respBody);

                    // transient → backoff + jitter
                    if (resp.StatusCode is HttpStatusCode.RequestTimeout
                        or HttpStatusCode.TooManyRequests
                        or HttpStatusCode.BadGateway
                        or HttpStatusCode.ServiceUnavailable
                        or HttpStatusCode.GatewayTimeout)
                    {
                        await Task.Delay(400 * attempt * attempt + Random.Shared.Next(0, 250));
                        continue;
                    }

                    return (false, $"HTTP {(int)resp.StatusCode}: {resp.ReasonPhrase}; body: {respBody}");
                }
                catch (Exception ex)
                {
                    lastEx = ex;
                    await Task.Delay(400 * attempt * attempt + Random.Shared.Next(0, 250));
                }
            }

            return (false, $"post-failed after {maxAttempts} attempts: {lastEx?.Message}");
        }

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

                foreach (var league in leagues)
                {
                    Console.WriteLine($"\n--- Processing league: {league} ---");

                  await HandleRandomPopup(page);

// 🔴 MARATHON-STYLE RESET (ONLY ADDITION)
await UncheckAllLeagues_Domusbet(page);

// ✅ click ONE league, not accumulated
await ClickLeagueAndLoadOdds(page, league);


                    // Extract odds
                    await ExtractOddsAsync(page, $"{sport}_{league.Replace(" ", "_")}.json");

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

        // DomusScraper.cs  (add inside DomusScraper class)
        public static async Task RunSinglePageAsync(IPage page, string? startSport = null)
        {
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

                foreach (var league in leagues)
                {
                    Console.WriteLine($"\n--- League: {league} ---");
                   await HandleRandomPopup(page);

// 🔴 MARATHON-STYLE RESET (ONLY ADDITION)
await UncheckAllLeagues_Domusbet(page);

// ✅ click ONE league, not accumulated
await ClickLeagueAndLoadOdds(page, league);


                    // file name like before
                    await ExtractOddsAsync(page, $"{sport}_{league.Replace(" ", "_")}.json");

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

        private static string BuildHcpSummary(Dictionary<string, Dictionary<string, string>> hcp)
        {
            if (hcp == null || hcp.Count == 0) return "";
            var parsed = new SortedDictionary<double, (string One, string Two)>();
            var fallback = new SortedDictionary<string, (string One, string Two)>(StringComparer.Ordinal);

            foreach (var (lineKey, sides) in hcp)
            {
                var one = sides.TryGetValue("1", out var v1) ? v1 : null;
                var two = sides.TryGetValue("2", out var v2) ? v2 : null;

                if (double.TryParse(lineKey.Replace(',', '.'), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var lineNum))
                    parsed[lineNum] = (one ?? "", two ?? "");
                else
                    fallback[lineKey] = (one ?? "", two ?? "");
            }

            var parts = new List<string>();
            foreach (var kv in parsed)
                parts.Add($"{kv.Key.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)} (1: {kv.Value.One ?? "-"}, 2: {kv.Value.Two ?? "-"})");
            foreach (var kv in fallback)
                parts.Add($"{kv.Key} (1: {kv.Value.One ?? "-"}, 2: {kv.Value.Two ?? "-"})");

            return string.Join(" | ", parts);
        }

        private static string BuildOUSummary(Dictionary<string, Dictionary<string, string>> ou)
        {
            if (ou == null || ou.Count == 0) return "";
            var parsed = new SortedDictionary<double, (string Under, string Over)>();
            var fallback = new SortedDictionary<string, (string Under, string Over)>(StringComparer.Ordinal);

            foreach (var (lineKey, sides) in ou)
            {
                var un = sides.TryGetValue("UNDER", out var u) ? u : null;
                var ov = sides.TryGetValue("OVER", out var v) ? v : null;

                if (double.TryParse(lineKey.Replace(',', '.'), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var lineNum))
                    parsed[lineNum] = (un ?? "", ov ?? "");
                else
                    fallback[lineKey] = (un ?? "", ov ?? "");
            }

            var parts = new List<string>();
            foreach (var kv in parsed)
                parts.Add($"{kv.Key:0.##} (UNDER: {kv.Value.Under ?? "-"}, OVER: {kv.Value.Over ?? "-"})");
            foreach (var kv in fallback)
                parts.Add($"{kv.Key} (UNDER: {kv.Value.Under ?? "-"}, OVER: {kv.Value.Over ?? "-"})");

            return string.Join(" | ", parts);
        }

        private static string NormalizeHcpLine(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            var t = s.Trim().Replace(",", ".").Replace('\u00A0', ' ');
            var m = Regex.Match(t, @"[+\-]?\d+(?:\.\d+)?");
            return m.Success ? m.Value : t;
        }

        private static string NormalizeOUTotalLine(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            var t = s.Trim().Replace(",", ".").Replace('\u00A0', ' ');
            var m = Regex.Match(t, @"[+\-]?\d+(?:\.\d+)?");
            return m.Success ? m.Value : t;
        }

        private static async Task<List<(string line, string under, string over)>> ParseNearestOUTotalMenuAsync(IPage page, ILocator anyButtonInRow)
        {
            try { await page.WaitForSelectorAsync(".dropdown-menu.show", new() { State = WaitForSelectorState.Visible, Timeout = 800 }); } catch { }

            var btnHandle = await anyButtonInRow.ElementHandleAsync();
            if (btnHandle == null) return new();

            string json = await page.EvaluateAsync<string>(@"(button) => {
      const T = s => (s||'').toString().trim();
      const vis = el => {
        if (!el) return false;
        const s = getComputedStyle(el), r = el.getBoundingClientRect();
        return s.visibility !== 'hidden' && s.display !== 'none' && r.width > 0 && r.height > 0;
      };
      const center = el => { const r = el.getBoundingClientRect(); return {x:(r.left+r.right)/2, y:(r.top+r.bottom)/2}; };
      const btnC = center(button);

      const menus = Array.from(document.querySelectorAll('.dropdown-menu.show')).filter(vis);
      if (!menus.length) return '[]';
      let box = null, best = Infinity;
      for (const m of menus) {
        const c = center(m), d2 = (c.x - btnC.x)**2 + (c.y - btnC.y)**2;
        if (d2 < best) { best = d2; box = m; }
      }
      if (!box) return '[]';

      let lists = Array.from(box.querySelectorAll('.dropdown-content .lista-quote.colonne-3')).filter(vis);
      lists = lists.filter(l => l.querySelector('a.dropdown-item'));
      if (!lists.length) lists = Array.from(box.querySelectorAll('.lista-quote')).filter(l => vis(l) && l.querySelector('a.dropdown-item'));
      if (!lists.length) return '[]';

      let list = null, b = Infinity;
      for (const L of lists) {
        const c = center(L), d2 = (c.x - btnC.x)**2 + (c.y - btnC.y)**2;
        if (d2 < b) { b = d2; list = L; }
      }
      if (!list) return '[]';

      const kids = Array.from(list.children || []);
      const out = [];
      for (let i = 0; i < kids.length; i++) {
        const k = kids[i];
        if (!(k.matches && k.matches('a.dropdown-item'))) continue;
        const raw = T(k.textContent);

        let under = '', over = '', seen = 0;
        for (let j = i + 1; j < kids.length && seen < 2; j++) {
          const n = kids[j];
          if (!(n.matches && n.matches('.contenitoreSingolaQuota'))) continue;
          const lab = T(n.querySelector('.titoloQuotazione')?.textContent).toUpperCase();
          const val = T(n.querySelector('.tipoQuotazione_1')?.textContent);
          if (lab === 'UNDER' && !under) { under = val; seen++; }
          else if (lab === 'OVER' && !over) { over = val; seen++; }
        }
        if (raw && (under || over)) out.push([raw, under, over]);
      }
      return JSON.stringify(out);
    }", btnHandle);

            var lines = new List<(string, string, string)>();
            try
            {
                using var doc = JsonDocument.Parse(json);
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    var raw = item[0].GetString() ?? "";
                    var under = item[1].GetString() ?? "";
                    var over = item[2].GetString() ?? "";
                    if (!string.IsNullOrWhiteSpace(raw) && (!string.IsNullOrWhiteSpace(under) || !string.IsNullOrWhiteSpace(over)))
                        lines.Add((raw, under, over));
                }
            }
            catch { }
            return lines;
        }

        private static async Task<List<(string line, string one, string two)>> ParseNearestTTMenuAsync(IPage page, ILocator ttButton)
        {
            try { await page.WaitForSelectorAsync(".dropdown-menu.show", new() { State = WaitForSelectorState.Visible, Timeout = 800 }); } catch { }

            var btnHandle = await ttButton.ElementHandleAsync();
            if (btnHandle == null) return new();

            string json = await page.EvaluateAsync<string>(@"(button) => {
      const T = s => (s||'').toString().trim();
      const vis = el => {
        if (!el) return false;
        const s = getComputedStyle(el), r = el.getBoundingClientRect();
        return s.visibility !== 'hidden' && s.display !== 'none' && r.width > 0 && r.height > 0;
      };
      const center = el => { const r = el.getBoundingClientRect(); return {x:(r.left+r.right)/2, y:(r.top+r.bottom)/2}; };
      const btnC = center(button);

      const menus = Array.from(document.querySelectorAll('.dropdown-menu.show')).filter(vis);
      if (!menus.length) return '[]';
      let box = null, best = Infinity;
      for (const m of menus) {
        const c = center(m), d2 = (c.x - btnC.x)**2 + (c.y - btnC.y)**2;
        if (d2 < best) { best = d2; box = m; }
      }
      if (!box) return '[]';

      let lists = Array.from(box.querySelectorAll('.dropdown-content .lista-quote.colonne-3')).filter(vis);
lists = lists.filter(l => l.querySelector('a.dropdown-item'));
if (!lists.length) lists = Array.from(box.querySelectorAll('.lista-quote.colonne-3')).filter(l => vis(l) && l.querySelector('a.dropdown-item'));
if (!lists.length) return '[]';


      let list = null, b = Infinity;
      for (const L of lists) {
        const c = center(L), d2 = (c.x - btnC.x)**2 + (c.y - btnC.y)**2;
        if (d2 < b) { b = d2; list = L; }
      }
      if (!list) return '[]';

      const kids = Array.from(list.children || []);
      const out = [];
      for (let i = 0; i < kids.length; i++) {
        const node = kids[i];
        if (!(node.matches && node.matches('a.dropdown-item'))) continue;

        const rawLine = T(node.textContent);

        let one = '', two = '', seen = 0;
        for (let j = i + 1; j < kids.length && seen < 2; j++) {
          const n = kids[j];
          if (!(n.matches && n.matches('.contenitoreSingolaQuota'))) continue;

          const lab = T(n.querySelector('.titoloQuotazione')?.textContent).toUpperCase();
          const val = T(n.querySelector('.tipoQuotazione_1')?.textContent);

          if (lab === '1' && !one) { one = val; seen++; }
          else if (lab === '2' && !two) { two = val; seen++; }
        }
        if (rawLine && (one || two)) out.push([rawLine, one, two]);
      }
      return JSON.stringify(out);
    }", btnHandle);

            var lines = new List<(string, string, string)>();
            try
            {
                using var doc = JsonDocument.Parse(json);
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    var raw = item.GetArrayLength() > 0 ? item[0].GetString() ?? "" : "";
                    var one = item.GetArrayLength() > 1 ? item[1].GetString() ?? "" : "";
                    var two = item.GetArrayLength() > 2 ? item[2].GetString() ?? "" : "";
                    if (!string.IsNullOrWhiteSpace(raw) && (!string.IsNullOrWhiteSpace(one) || !string.IsNullOrWhiteSpace(two)))
                        lines.Add((raw, one, two));
                }
            }
            catch { }
            return lines;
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
        return;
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

        private class MatchData
        {
            public string Teams { get; set; }
            public Dictionary<string, string> Odds { get; set; }

            // Marathonbet parity:
            public Dictionary<string, Dictionary<string, string>> TTPlusHandicap { get; set; }
            public Dictionary<string, Dictionary<string, string>> OUTotals { get; set; }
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
        private static async Task ExtractAmericanFootballThreePhaseAsync(IPage page, string fileName)
        {
            Console.WriteLine("AF: Phase 0 - scanning fixtures list...");
            var matchesList = new List<(string Teams, Dictionary<string, string> BaseOdds,
                                        Dictionary<string, Dictionary<string, string>> OUTotals,
                                        Dictionary<string, Dictionary<string, string>> Hcp)>();

            var matchContainers = page.Locator(".tabellaQuoteSquadre");
            int matchCount = await matchContainers.CountAsync();
            Console.WriteLine($"AF: fixtures found: {matchCount}");

            static async Task<string?> ReadTeamsAsync(ILocator row)
            {
                try
                {
                    var bolds = await row.Locator("p.font-weight-bold").AllInnerTextsAsync();
                    var teams = new List<string>();
                    foreach (var t in bolds)
                    {
                        var cleaned = (t ?? "").Replace('\u00A0', ' ').Trim();
                        if (string.IsNullOrWhiteSpace(cleaned)) continue;
                        var norm = Regex.Replace(cleaned, @"\s+", " ");
                        if (norm.Equals("vs", StringComparison.OrdinalIgnoreCase)) continue;
                        teams.Add(norm);
                        if (teams.Count == 2) break;
                    }
                    if (teams.Count == 2) return $"{teams[0]} vs {teams[1]}";
                }
                catch { }
                return null;
            }

            static async Task<(string line, string under, string over)?> ReadInlineOUAsync(ILocator row)
                => await ExtractInlineOUTotalsAsync(row);

            static async Task<(string line, string one, string two)?> ReadInlineHcpAsync(ILocator row)
                => await ExtractInlineHcpNoDropdownAsync(row);

            static async Task ClickAFMacroAsync(IPage page, string macroText)
            {
                try
                {
                    var sel = $"div.elemento-macro.elementoDropdown:has(p:has-text('{macroText}'))";
                    var btn = page.Locator(sel).First;
                    if (await btn.IsVisibleAsync(new() { Timeout = 800 }))
                    {
                        var cls = await btn.GetAttributeAsync("class") ?? "";
                        if (cls.IndexOf("icona-selezionata", StringComparison.OrdinalIgnoreCase) >= 0) return;

                        await btn.ScrollIntoViewIfNeededAsync();
                        await btn.ClickAsync(new() { Timeout = 2000 });
                        await page.WaitForTimeoutAsync(250);
                    }
                }
                catch { }
            }

            // Phase 1 — 1-X-2
            Console.WriteLine("AF: Phase 1 - extracting 1-X-2...");
            for (int i = 0; i < matchCount; i++)
            {
                var row = matchContainers.Nth(i);

                // keep your existing scroll rhythm
                try
                {
                    await page.EvaluateAsync(@"(index) => {
                const c = document.querySelector('#primo-blocco-sport');
                const items = c?.querySelectorAll('.tabellaQuoteSquadre');
                if (items && items[index]) items[index].scrollIntoView({behavior:'instant', block:'center'});
            }", i);
                    await page.WaitForTimeoutAsync(250);
                }
                catch { }

                var teams = await ReadTeamsAsync(row);
                if (string.IsNullOrWhiteSpace(teams)) continue;

                var baseOdds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                try
                {
                    var grid = row.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First;
                    var cells = grid.Locator(
                        "div.gridInterernaQuotazioni .contenitoreSingolaQuota, " +
                        "div.tabellaQuoteNew .contenitoreSingolaQuota, " +
                        ".gridInterernaQuotazioni .contenitoreSingolaQuota, " +
                        ".tabellaQuoteNew .contenitoreSingolaQuota");

                    int cCount = await cells.CountAsync();
                    for (int j = 0; j < cCount; j++)
                    {
                        var cell = cells.Nth(j);
                        try
                        {
                            string label = (await cell.Locator(".titoloQuotazione").InnerTextAsync()).Trim().ToUpperInvariant();
                            string value = (await cell.Locator(".tipoQuotazione_1").InnerTextAsync()).Trim();

                            if (label == "1" || label == "2" || label == "X")
                            {
                                if (!baseOdds.ContainsKey(label)) baseOdds[label] = value;
                            }
                        }
                        catch { }
                    }
                }
                catch { }

                matchesList.Add((teams!, baseOdds,
                    new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase),
                    new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase)));
            }

            // Phase 2 — Under/Over
            Console.WriteLine("AF: Phase 2 - clicking Under/Over header and extracting...");
            await ClickAFMacroAsync(page, "Under/Over");

            for (int i = 0; i < matchCount; i++)
            {
                var row = matchContainers.Nth(i);

                try
                {
                    await page.EvaluateAsync(@"(index) => {
                const c = document.querySelector('#primo-blocco-sport');
                const items = c?.querySelectorAll('.tabellaQuoteSquadre');
                if (items && items[index]) items[index].scrollIntoView({behavior:'instant', block:'center'});
            }", i);
                    await page.WaitForTimeoutAsync(250);
                }
                catch { }

                var teams = await ReadTeamsAsync(row);
                if (string.IsNullOrWhiteSpace(teams)) continue;

                var idx = matchesList.FindIndex(m => m.Teams == teams);
                if (idx < 0) continue;
                var entry = matchesList[idx];

                // inline OU
                try
                {
                    var inline = await ReadInlineOUAsync(row.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First);
                    if (inline is { } got)
                    {
                        var norm = NormalizeOUTotalLine(got.line);
                        if (!string.IsNullOrWhiteSpace(norm))
                        {
                            var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                            if (!string.IsNullOrWhiteSpace(got.under)) sides["UNDER"] = got.under.Trim();
                            if (!string.IsNullOrWhiteSpace(got.over)) sides["OVER"] = got.over.Trim();
                            if (sides.Count > 0) entry.OUTotals[norm] = sides;
                        }
                    }
                }
                catch { }

                // dropdown OU
                try
                {
                    var r = row.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First;
                    var buttons = r.Locator("button.dropdown-toggle");
                    int btnCount = 0; try { btnCount = await buttons.CountAsync(); } catch { }

                    for (int b = 0; b < btnCount; b++)
                    {
                        var btn = buttons.Nth(b);
                        try
                        {
                            if (!await btn.IsVisibleAsync(new() { Timeout = 300 })) continue;
                            await btn.ScrollIntoViewIfNeededAsync();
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
                                if (sides.Count > 0) entry.OUTotals[line] = sides;
                            }
                        }
                        catch { }
                        finally { try { await btn.ClickAsync(new() { Timeout = 300, Force = true }); } catch { } }
                    }
                }
                catch { }

                matchesList[idx] = entry;
            }

            // Phase 3 — Handicap
            Console.WriteLine("AF: Phase 3 - clicking Handicap header and extracting...");
            await ClickAFMacroAsync(page, "Handicap");

            for (int i = 0; i < matchCount; i++)
            {
                var row = matchContainers.Nth(i);

                try
                {
                    await page.EvaluateAsync(@"(index) => {
                const c = document.querySelector('#primo-blocco-sport');
                const items = c?.querySelectorAll('.tabellaQuoteSquadre');
                if (items && items[index]) items[index].scrollIntoView({behavior:'instant', block:'center'});
            }", i);
                }
                catch { }
                await page.WaitForTimeoutAsync(250);

                var teams = await ReadTeamsAsync(row);
                if (string.IsNullOrWhiteSpace(teams)) continue;

                var idx = matchesList.FindIndex(m => m.Teams == teams);
                if (idx < 0) continue;
                var entry = matchesList[idx];

                // inline handicap
                try
                {
                    var inline = await ReadInlineHcpAsync(row.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First);
                    if (inline is { } h)
                    {
                        var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        if (!string.IsNullOrWhiteSpace(h.one)) sides["1"] = h.one;
                        if (!string.IsNullOrWhiteSpace(h.two)) sides["2"] = h.two;
                        if (sides.Count > 0)
                        {
                            var line = NormalizeHcpLine(h.line);
                            if (!string.IsNullOrWhiteSpace(line)) entry.Hcp[line] = sides;
                        }
                    }
                }
                catch { }

                // dropdown handicap
                try
                {
                    var r = row.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First;
                    var buttons = r.Locator("button.dropdown-toggle");
                    int btnCount = 0; try { btnCount = await buttons.CountAsync(); } catch { }

                    for (int b = 0; b < btnCount; b++)
                    {
                        var btn = buttons.Nth(b);
                        try
                        {
                            if (!await btn.IsVisibleAsync(new() { Timeout = 300 })) continue;
                            await btn.ScrollIntoViewIfNeededAsync();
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
                                if (sides.Count > 0) entry.Hcp[line] = sides;
                            }
                        }
                        catch { }
                        finally { try { await btn.ClickAsync(new() { Timeout = 300, Force = true }); } catch { } }
                    }
                }
                catch { }

                matchesList[idx] = entry;
            }

            // Build + POST + export (same as your end section)
            Console.WriteLine("AF: Building payloads...");
            var eurobetShape = new List<Dictionary<string, object>>();
            foreach (var m in matchesList)
            {
                var payload = BuildClientPayload(
                    teams: m.Teams,
                    sportLabel: "americanfootball",
                    isSoccer: false,
                    baseOdds: m.BaseOdds,
                    ouTotals: m.OUTotals,
                    oneTwoHandicapLines: m.Hcp
                );
                eurobetShape.Add(payload);
            }

            int posted = 0, failed = 0;
            foreach (var payload in eurobetShape)
            {
                string teams = payload.TryGetValue("Teams", out var tObj) ? Convert.ToString(tObj) ?? "?" : "?";
                var (ok, respBody) = await PostJsonWithRetryAsync(POST_ENDPOINT, payload);
                if (ok) posted++; else failed++;
                Console.WriteLine($"{(ok ? "✅" : "❌")} [Domusbet AF] {teams} → {respBody}");
                await Task.Delay(250);
            }
            Console.WriteLine($"POST summary [Domusbet AF]: {posted} ok, {failed} failed.");

            var jsonOutput = JsonSerializer.Serialize(
                eurobetShape,
                new JsonSerializerOptions
                {
                    WriteIndented = true,
                    DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                });

            await File.WriteAllTextAsync(fileName, jsonOutput, Encoding.UTF8);
            Console.WriteLine($"\n✅ AF Eurobet-identical JSON exported to {fileName}");
        }


        // [ADD START — ExtractBaseballThreePhaseAsync]
        // === NEW: Baseball 3-phase extractor (1-X-2 → Under/Over → Handicap) ===
        private static async Task ExtractBaseballThreePhaseAsync(IPage page, string fileName)
        {
            Console.WriteLine("BB: Phase 0 - scanning fixtures list...");
            var matchesList = new List<(string Teams, Dictionary<string, string> BaseOdds,
                                        Dictionary<string, Dictionary<string, string>> OUTotals,
                                        Dictionary<string, Dictionary<string, string>> Hcp)>();

            var matchContainers = page.Locator(".tabellaQuoteSquadre");
            int matchCount = await matchContainers.CountAsync();
            Console.WriteLine($"BB: fixtures found: {matchCount}");

            static async Task<string?> ReadTeamsAsync(ILocator row)
            {
                try
                {
                    var bolds = await row.Locator("p.font-weight-bold").AllInnerTextsAsync();
                    var teams = new List<string>();
                    foreach (var t in bolds)
                    {
                        var cleaned = (t ?? "").Replace('\u00A0', ' ').Trim();
                        if (string.IsNullOrWhiteSpace(cleaned)) continue;
                        var norm = Regex.Replace(cleaned, @"\s+", " ");
                        if (norm.Equals("vs", StringComparison.OrdinalIgnoreCase)) continue;
                        teams.Add(norm);
                        if (teams.Count == 2) break;
                    }
                    if (teams.Count == 2) return $"{teams[0]} vs {teams[1]}";
                }
                catch { }
                return null;
            }

            static async Task<(string line, string under, string over)?> ReadInlineOUAsync(ILocator row)
                => await ExtractInlineOUTotalsAsync(row);

            static async Task<(string line, string one, string two)?> ReadInlineHcpAsync(ILocator row)
                => await ExtractInlineHcpNoDropdownAsync(row);

            static async Task ClickBBMacroAsync(IPage page, string macroText)
            {
                try
                {
                    var sel = $"div.elemento-macro.elementoDropdown:has(p:has-text('{macroText}'))";
                    var btn = page.Locator(sel).First;
                    if (await btn.IsVisibleAsync(new() { Timeout = 800 }))
                    {
                        var cls = await btn.GetAttributeAsync("class") ?? "";
                        if (cls.IndexOf("icona-selezionata", StringComparison.OrdinalIgnoreCase) >= 0) return;

                        await btn.ScrollIntoViewIfNeededAsync();
                        await btn.ClickAsync(new() { Timeout = 2000 });
                        await page.WaitForTimeoutAsync(250);
                    }
                }
                catch { }
            }

            // Phase 1 — 1-X-2
            Console.WriteLine("BB: Phase 1 - extracting 1-X-2...");
            for (int i = 0; i < matchCount; i++)
            {
                var row = matchContainers.Nth(i);

                try
                {
                    await page.EvaluateAsync(@"(index) => {
                const c = document.querySelector('#primo-blocco-sport');
                const items = c?.querySelectorAll('.tabellaQuoteSquadre');
                if (items && items[index]) items[index].scrollIntoView({behavior:'instant', block:'center'});
            }", i);
                    await page.WaitForTimeoutAsync(250);
                }
                catch { }

                var teams = await ReadTeamsAsync(row);
                if (string.IsNullOrWhiteSpace(teams)) continue;

                var baseOdds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                try
                {
                    var grid = row.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First;
                    var cells = grid.Locator(
                        "div.gridInterernaQuotazioni .contenitoreSingolaQuota, " +
                        "div.tabellaQuoteNew .contenitoreSingolaQuota, " +
                        ".gridInterernaQuotazioni .contenitoreSingolaQuota, " +
                        ".tabellaQuoteNew .contenitoreSingolaQuota");

                    int cCount = await cells.CountAsync();
                    for (int j = 0; j < cCount; j++)
                    {
                        var cell = cells.Nth(j);
                        try
                        {
                            string label = (await cell.Locator(".titoloQuotazione").InnerTextAsync()).Trim().ToUpperInvariant();
                            string value = (await cell.Locator(".tipoQuotazione_1").InnerTextAsync()).Trim();

                            if (label == "1" || label == "2" || label == "X")
                            {
                                if (!baseOdds.ContainsKey(label)) baseOdds[label] = value;
                            }
                        }
                        catch { }
                    }
                }
                catch { }

                matchesList.Add((teams!, baseOdds,
                    new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase),
                    new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase)));
            }

            // Phase 2 — Under/Over
            Console.WriteLine("BB: Phase 2 - clicking Under/Over header and extracting...");
            await ClickBBMacroAsync(page, "Under/Over");

            for (int i = 0; i < matchCount; i++)
            {
                var row = matchContainers.Nth(i);

                try
                {
                    await page.EvaluateAsync(@"(index) => {
                const c = document.querySelector('#primo-blocco-sport');
                const items = c?.querySelectorAll('.tabellaQuoteSquadre');
                if (items && items[index]) items[index].scrollIntoView({behavior:'instant', block:'center'});
            }", i);
                    await page.WaitForTimeoutAsync(250);
                }
                catch { }

                var teams = await ReadTeamsAsync(row);
                if (string.IsNullOrWhiteSpace(teams)) continue;

                var idx = matchesList.FindIndex(m => m.Teams == teams);
                if (idx < 0) continue;
                var entry = matchesList[idx];

                // inline OU
                try
                {
                    var inline = await ReadInlineOUAsync(row.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First);
                    if (inline is { } got)
                    {
                        var norm = NormalizeOUTotalLine(got.line);
                        if (!string.IsNullOrWhiteSpace(norm))
                        {
                            var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                            if (!string.IsNullOrWhiteSpace(got.under)) sides["UNDER"] = got.under.Trim();
                            if (!string.IsNullOrWhiteSpace(got.over)) sides["OVER"] = got.over.Trim();
                            if (sides.Count > 0) entry.OUTotals[norm] = sides;
                        }
                    }
                }
                catch { }

                // dropdown OU
                try
                {
                    var r = row.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First;
                    var buttons = r.Locator("button.dropdown-toggle");
                    int btnCount = 0; try { btnCount = await buttons.CountAsync(); } catch { }

                    for (int b = 0; b < btnCount; b++)
                    {
                        var btn = buttons.Nth(b);
                        try
                        {
                            if (!await btn.IsVisibleAsync(new() { Timeout = 300 })) continue;
                            await btn.ScrollIntoViewIfNeededAsync();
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
                                if (sides.Count > 0) entry.OUTotals[line] = sides;
                            }
                        }
                        catch { }
                        finally { try { await btn.ClickAsync(new() { Timeout = 300, Force = true }); } catch { } }
                    }
                }
                catch { }

                matchesList[idx] = entry;
            }

            // Phase 3 — Handicap
            Console.WriteLine("BB: Phase 3 - clicking Handicap header and extracting...");
            await ClickBBMacroAsync(page, "Handicap");

            for (int i = 0; i < matchCount; i++)
            {
                var row = matchContainers.Nth(i);

                try
                {
                    await page.EvaluateAsync(@"(index) => {
                const c = document.querySelector('#primo-blocco-sport');
                const items = c?.querySelectorAll('.tabellaQuoteSquadre');
                if (items && items[index]) items[index].scrollIntoView({behavior:'instant', block:'center'});
            }", i);
                }
                catch { }
                await page.WaitForTimeoutAsync(250);

                var teams = await ReadTeamsAsync(row);
                if (string.IsNullOrWhiteSpace(teams)) continue;

                var idx = matchesList.FindIndex(m => m.Teams == teams);
                if (idx < 0) continue;
                var entry = matchesList[idx];

                // inline handicap
                try
                {
                    var inline = await ReadInlineHcpAsync(row.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First);
                    if (inline is { } h)
                    {
                        var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        if (!string.IsNullOrWhiteSpace(h.one)) sides["1"] = h.one;
                        if (!string.IsNullOrWhiteSpace(h.two)) sides["2"] = h.two;
                        if (sides.Count > 0)
                        {
                            var line = NormalizeHcpLine(h.line);
                            if (!string.IsNullOrWhiteSpace(line)) entry.Hcp[line] = sides;
                        }
                    }
                }
                catch { }

                // dropdown handicap
                try
                {
                    var r = row.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First;
                    var buttons = r.Locator("button.dropdown-toggle");
                    int btnCount = 0; try { btnCount = await buttons.CountAsync(); } catch { }

                    for (int b = 0; b < btnCount; b++)
                    {
                        var btn = buttons.Nth(b);
                        try
                        {
                            if (!await btn.IsVisibleAsync(new() { Timeout = 300 })) continue;
                            await btn.ScrollIntoViewIfNeededAsync();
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
                                if (sides.Count > 0) entry.Hcp[line] = sides;
                            }
                        }
                        catch { }
                        finally { try { await btn.ClickAsync(new() { Timeout = 300, Force = true }); } catch { } }
                    }
                }
                catch { }

                matchesList[idx] = entry;
            }

            // Build + POST + export
            Console.WriteLine("BB: Building payloads...");
            var eurobetShape = new List<Dictionary<string, object>>();
            foreach (var m in matchesList)
            {
                var payload = BuildClientPayload(
                    teams: m.Teams,
                    sportLabel: "baseball",
                    isSoccer: false,
                    baseOdds: m.BaseOdds,
                    ouTotals: m.OUTotals,
                    oneTwoHandicapLines: m.Hcp
                );
                eurobetShape.Add(payload);
            }

            int posted = 0, failed = 0;
            foreach (var payload in eurobetShape)
            {
                string teams = payload.TryGetValue("Teams", out var tObj) ? Convert.ToString(tObj) ?? "?" : "?";
                var (ok, respBody) = await PostJsonWithRetryAsync(POST_ENDPOINT, payload);
                if (ok) posted++; else failed++;
                Console.WriteLine($"{(ok ? "✅" : "❌")} [Domusbet BB] {teams} → {respBody}");
                await Task.Delay(250);
            }
            Console.WriteLine($"POST summary [Domusbet BB]: {posted} ok, {failed} failed.");

            var jsonOutput = JsonSerializer.Serialize(
                eurobetShape,
                new JsonSerializerOptions
                {
                    WriteIndented = true,
                    DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                });

            await File.WriteAllTextAsync(fileName, jsonOutput, Encoding.UTF8);
            Console.WriteLine($"\n✅ BB Eurobet-identical JSON exported to {fileName}");
        }
        // [ADD END — ExtractBaseballThreePhaseAsync]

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


        // Build EXACT Eurobet master payload shape for Domus data
        // Build EXACT Eurobet master payload shape for Domus data (explicit sport label)
        // Build EXACT Eurobet master payload shape for Domus data (explicit sport label)
        // ===== REPLACE: BuildClientPayload(...) ENTIRE METHOD =====
        // ===== REPLACE ENTIRE METHOD: BuildClientPayload(...) =====
        private static Dictionary<string, object> BuildClientPayload(
            string teams,
            string sportLabel,                                  // e.g. "americanfootball"
            bool isSoccer,                                      // soccer-specific behavior
            Dictionary<string, string> baseOdds,                // "1","X","2", etc.
            Dictionary<string, Dictionary<string, string>> ouTotals,   // line -> { "UNDER": "...", "OVER": "..." }
            Dictionary<string, Dictionary<string, string>> oneTwoHandicapLines // line -> { "1": "...", "2": "..." }
        )
        {
            var odds = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

            // --- Base odds ---
            if (baseOdds != null)
            {
                if (isSoccer)
                {
                    if (baseOdds.TryGetValue("1", out var s1) && TryParseDoubleLoose(s1) is double d1) odds["1"] = d1;
                    if (baseOdds.TryGetValue("X", out var sx) && TryParseDoubleLoose(sx) is double dx) odds["X"] = dx;
                    if (baseOdds.TryGetValue("2", out var s2) && TryParseDoubleLoose(s2) is double d2) odds["2"] = d2;
                     if (baseOdds.TryGetValue("1X", out var s1x) && TryParseDoubleLoose(s1x) is double d1x) odds["1X"] = d1x;
        if (baseOdds.TryGetValue("12", out var s12) && TryParseDoubleLoose(s12) is double d12) odds["12"] = d12;
        if (baseOdds.TryGetValue("X2", out var sx2) && TryParseDoubleLoose(sx2) is double dx2) odds["X2"] = dx2;

                    if (baseOdds.TryGetValue("GOAL", out var sgg) && TryParseDoubleLoose(sgg) is double dgg) odds["GG"] = dgg;
                    if (baseOdds.TryGetValue("NOGOAL", out var sng) && TryParseDoubleLoose(sng) is double dng) odds["NG"] = dng;
                }
                
                else
                {
                    // Non-soccer defaults
                    // Non-soccer defaults: 1/2
                    if (baseOdds.TryGetValue("1", out var s1) && TryParseDoubleLoose(s1) is double d1) odds["1"] = d1;
                    if (baseOdds.TryGetValue("2", out var s2) && TryParseDoubleLoose(s2) is double d2) odds["2"] = d2;

                    // ✅ Rugby supports draw "X"
                    if (sportLabel.Equals("rugby", StringComparison.OrdinalIgnoreCase) &&
                        baseOdds.TryGetValue("X", out var sx) && TryParseDoubleLoose(sx) is double dxR)
                    {
                        odds["X"] = dxR;
                    }

                    // ✅ American Football: include X if present on the grid
                    if (sportLabel.Equals("americanfootball", StringComparison.OrdinalIgnoreCase) &&
                        baseOdds.TryGetValue("X", out var sxa) && TryParseDoubleLoose(sxa) is double dxA)
                    {
                        odds["X"] = dxA;
                    }
                    // [ADD START — Ice Hockey include X]
                    // ✅ Ice Hockey: include X if present on the grid
                    if (sportLabel.Equals("icehockey", StringComparison.OrdinalIgnoreCase) &&
                        baseOdds.TryGetValue("X", out var sxh) && TryParseDoubleLoose(sxh) is double dxH)
                    {
                        odds["X"] = dxH;
                    }
                    // [ADD END — Ice Hockey include X]

                    // [ADD START — Baseball include X]
                    // ✅ Baseball: include X if present on the grid
                    if (sportLabel.Equals("baseball", StringComparison.OrdinalIgnoreCase) &&
                        baseOdds.TryGetValue("X", out var sxb) && TryParseDoubleLoose(sxb) is double dxb)
                    {
                        odds["X"] = dxb;
                    }
                    // [ADD END — Baseball include X]

                }
            }

            // --- O/U ---
            if (ouTotals != null && ouTotals.Count > 0)
            {
                var ouDict = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

                foreach (var (lineRaw, sides) in ouTotals)
                {
                    var lineKey = ExtractNumericKey(lineRaw, allowSign: false); // e.g., "41.5"
                    if (string.IsNullOrEmpty(lineKey)) continue;

                    // Soccer keeps ONLY 2.5; others keep all lines
                    if (isSoccer && !lineKey.Equals("2.5", StringComparison.Ordinal)) continue;

                    sides.TryGetValue("UNDER", out var uStr);
                    sides.TryGetValue("OVER", out var oStr);

                    var u = TryParseDoubleLoose(uStr);
                    var o = TryParseDoubleLoose(oStr);

                    if (u.HasValue || o.HasValue)
                    {
                        ouDict[isSoccer ? "2.5" : lineKey] = new Dictionary<string, double?> { { "U", u }, { "O", o } };
                    }
                }

                if (ouDict.Count > 0) odds["O/U"] = ouDict;
            }

            // --- Handicap (keep for non-soccer) ---
            if (!isSoccer && oneTwoHandicapLines != null && oneTwoHandicapLines.Count > 0)
            {
                var hcap = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

                foreach (var (lineRaw, sides) in oneTwoHandicapLines)
                {
                    var lineKey = ExtractNumericKey(lineRaw, allowSign: true); // e.g., "+6.5"
                    if (string.IsNullOrEmpty(lineKey)) continue;

                    sides.TryGetValue("1", out var s1);
                    sides.TryGetValue("2", out var s2);

                    var v1 = TryParseDoubleLoose(s1);
                    var v2 = TryParseDoubleLoose(s2);

                    if (v1.HasValue || v2.HasValue)
                        hcap[lineKey] = new Dictionary<string, double?> { { "1", v1 }, { "2", v2 } };
                }

                if (hcap.Count > 0) odds["1 2 + Handicap"] = hcap;
            }

   var result = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
{
    ["sport"] = sportLabel,
    ["Teams"] = teams,
    ["Bookmaker"] = "Domusbet",
    ["Odds"] = odds
};

// Always include ISO-8601 UTC (same format Basketball used)
result["scraped_at_utc"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");

return result;

        }

        // ===== ADD BELOW: helper — ensure Rugby Handicap macro is ON =====
        private static async Task EnsureRugbyHandicapViewAsync(IPage page)
        {
            try
            {
                // Pick any macro that switches to Handicap view.
                // Example provided:
                // <div data-id="a-831" class="... elementoDropdown ..."><p>T/T Handicap</p></div>
                var macros = page.Locator("div.elemento-macro.elementoDropdown:has(p:has-text('Handicap'))");

                int count = 0; try { count = await macros.CountAsync(); } catch { }
                for (int i = 0; i < count; i++)
                {
                    var m = macros.Nth(i);
                    // If it's already selected it may have 'icona-selezionata' — skip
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

        // ===== ADD BELOW: helper — Rugby Handicap per row (inline + dropdown) =====
        private static async Task EnrichRugbyHandicapInRowAsync(
            IPage page, ILocator matchRow, Dictionary<string, Dictionary<string, string>> hcp)
        {
            var row = matchRow.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First;

            // A) Inline selected HCP (if the macro switched grid to Handicap and the row shows an inline selected line)
            var inline = await ExtractInlineHcpNoDropdownAsync(row);
            if (inline is { } h)
            {
                var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (!string.IsNullOrWhiteSpace(h.one)) sides["1"] = h.one;
                if (!string.IsNullOrWhiteSpace(h.two)) sides["2"] = h.two;
                if (sides.Count > 0) hcp[h.line] = sides;
            }

            // B) Dropdown — collect all 1/2 handicap lines closest to the opened menu
            var buttons = row.Locator("button.dropdown-toggle");
            int btnCount = 0; try { btnCount = await buttons.CountAsync(); } catch { }

            for (int b = 0; b < btnCount; b++)
            {
                var btn = buttons.Nth(b);
                try
                {
                    if (!await btn.IsVisibleAsync(new() { Timeout = 400 })) continue;

                    await btn.ScrollIntoViewIfNeededAsync();
                    await btn.ClickAsync(new() { Timeout = 1200 });
                    try { await page.WaitForSelectorAsync(".dropdown-menu.show", new() { Timeout = 800, State = WaitForSelectorState.Visible }); } catch { }

                    var tuples = await ParseNearestTTMenuAsync(page, btn); // (raw, 1, 2)
                    if (tuples.Count == 0) continue;

                    foreach (var (raw, one, two) in tuples)
                    {
                        var line = NormalizeHcpLine(raw);
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        if (!string.IsNullOrWhiteSpace(one)) sides["1"] = one.Trim();
                        if (!string.IsNullOrWhiteSpace(two)) sides["2"] = two.Trim();
                        if (sides.Count > 0) hcp[line] = sides;
                    }

                    // one dropdown per row is usually enough; remove this break if you want to parse all buttons
                    break;
                }
                catch { /* keep going */ }
                finally { try { await btn.ClickAsync(new() { Timeout = 300, Force = true }); } catch { } }
            }
        }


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
        private static async Task ExtractIceHockeyThreeStepAsync(IPage page, string fileName)
        {
            Console.WriteLine("HK: Phase 0 - scanning fixtures list...");
            var matchContainers = page.Locator(".tabellaQuoteSquadre");
            int matchCount = await matchContainers.CountAsync();
            Console.WriteLine($"HK: fixtures found: {matchCount}");

            var matches = new List<(string Teams,
                                    Dictionary<string, string> BaseOdds,
                                    Dictionary<string, Dictionary<string, string>> OUTotals,
                                    Dictionary<string, Dictionary<string, string>> Hcp)>();

            // helper to read teams
            static async Task<string?> ReadTeamsAsync(ILocator row)
            {
                try
                {
                    var bolds = await row.Locator("p.font-weight-bold").AllInnerTextsAsync();
                    var teams = new List<string>();
                    foreach (var t in bolds)
                    {
                        var cleaned = (t ?? "").Replace('\u00A0', ' ').Trim();
                        if (string.IsNullOrWhiteSpace(cleaned)) continue;
                        var norm = Regex.Replace(cleaned, @"\s+", " ");
                        if (norm.Equals("vs", StringComparison.OrdinalIgnoreCase)) continue;
                        teams.Add(norm);
                        if (teams.Count == 2) break;
                    }
                    if (teams.Count == 2) return $"{teams[0]} vs {teams[1]}";
                }
                catch { }
                return null;
            }

            // ---------- Phase 1: 1-X-2 ----------
            Console.WriteLine("HK: Phase 1 - extracting 1-X-2...");
            for (int i = 0; i < matchCount; i++)
            {
                var row = matchContainers.Nth(i);
                try
                {
                    await page.EvaluateAsync(@"(index) => {
                const c = document.querySelector('#primo-blocco-sport');
                const items = c?.querySelectorAll('.tabellaQuoteSquadre');
                if (items && items[index]) items[index].scrollIntoView({behavior:'instant', block:'center'});
            }", i);
                    await page.WaitForTimeoutAsync(200);
                }
                catch { }

                var teams = await ReadTeamsAsync(row);
                if (string.IsNullOrWhiteSpace(teams)) continue;

                var baseOdds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                try
                {
                    var grid = row.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First;
                    var cells = grid.Locator("div.gridInterernaQuotazioni .contenitoreSingolaQuota, div.tabellaQuoteNew .contenitoreSingolaQuota, .gridInterernaQuotazioni .contenitoreSingolaQuota, .tabellaQuoteNew .contenitoreSingolaQuota");
                    int cCount = await cells.CountAsync();
                    for (int j = 0; j < cCount; j++)
                    {
                        var cell = cells.Nth(j);
                        try
                        {
                            string label = (await cell.Locator(".titoloQuotazione").InnerTextAsync()).Trim().ToUpperInvariant();
                            string value = (await cell.Locator(".tipoQuotazione_1").InnerTextAsync()).Trim();
                            if (label is "1" or "X" or "2")
                                if (!baseOdds.ContainsKey(label)) baseOdds[label] = value;
                        }
                        catch { }
                    }
                }
                catch { }

                matches.Add((teams!, baseOdds,
                    new(StringComparer.OrdinalIgnoreCase), // OU
                    new(StringComparer.OrdinalIgnoreCase)  // Hcp
                ));
            }

            // ---------- Phase 2: Under/Over ----------
            Console.WriteLine("HK: Phase 2 - selecting Under/Over...");
            await ClickUnderOverExactAsync(page);
            await page.WaitForTimeoutAsync(150);

            for (int i = 0; i < matchCount; i++)
            {
                var row = matchContainers.Nth(i);
                try
                {
                    await page.EvaluateAsync(@"(index) => {
                const c = document.querySelector('#primo-blocco-sport');
                const items = c?.querySelectorAll('.tabellaQuoteSquadre');
                if (items && items[index]) items[index].scrollIntoView({behavior:'instant', block:'center'});
            }", i);
                    await page.WaitForTimeoutAsync(180);
                }
                catch { }

                var teams = await ReadTeamsAsync(row);
                if (string.IsNullOrWhiteSpace(teams)) continue;

                var idx = matches.FindIndex(m => m.Teams == teams);
                if (idx < 0) continue;
                var entry = matches[idx];

                // inline O/U
                try
                {
                    var inline = await ExtractInlineOUTotalsAsync(row.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First);
                    if (inline is { } got)
                    {
                        var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        if (!string.IsNullOrWhiteSpace(got.under)) sides["UNDER"] = got.under.Trim();
                        if (!string.IsNullOrWhiteSpace(got.over)) sides["OVER"] = got.over.Trim();
                        var norm = NormalizeOUTotalLine(got.line);
                        if (!string.IsNullOrWhiteSpace(norm) && sides.Count > 0) entry.OUTotals[norm] = sides;
                    }
                }
                catch { }

                // dropdown O/U
                try
                {
                    var r = row.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First;
                    var btn = r.Locator(".gridInterernaQuotazioni button.dropdown-toggle:not(.dropdown-toggle-no-arrow)").First;
                    if (await btn.IsVisibleAsync(new() { Timeout = 350 }))
                    {
                        await btn.ScrollIntoViewIfNeededAsync();
                        await btn.ClickAsync(new() { Timeout = 1200 });
                        try { await page.WaitForSelectorAsync(".dropdown-menu.show", new() { Timeout = 900, State = WaitForSelectorState.Visible }); } catch { }
                        var tuples = await ParseNearestOUTotalMenuAsync(page, btn);
                        foreach (var (raw, under, over) in tuples)
                        {
                            var line = NormalizeOUTotalLine(raw);
                            if (string.IsNullOrWhiteSpace(line)) continue;
                            var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                            if (!string.IsNullOrWhiteSpace(under)) sides["UNDER"] = under.Trim();
                            if (!string.IsNullOrWhiteSpace(over)) sides["OVER"] = over.Trim();
                            if (sides.Count > 0) entry.OUTotals[line] = sides;
                        }
                        try { await btn.ClickAsync(new() { Timeout = 300, Force = true }); } catch { }
                    }
                }
                catch { }

                matches[idx] = entry;
            }

            // ---------- Phase 3: T/T Handicap ----------
            Console.WriteLine("HK: Phase 3 - selecting T/T Handicap...");
            await ClickHandicapExactAsync(page);
            await page.WaitForTimeoutAsync(150);

            for (int i = 0; i < matchCount; i++)
            {
                var row = matchContainers.Nth(i);
                try
                {
                    await page.EvaluateAsync(@"(index) => {
                const c = document.querySelector('#primo-blocco-sport');
                const items = c?.querySelectorAll('.tabellaQuoteSquadre');
                if (items && items[index]) items[index].scrollIntoView({behavior:'instant', block:'center'});
            }", i);
                    await page.WaitForTimeoutAsync(180);
                }
                catch { }

                var teams = await ReadTeamsAsync(row);
                if (string.IsNullOrWhiteSpace(teams)) continue;

                var idx = matches.FindIndex(m => m.Teams == teams);
                if (idx < 0) continue;
                var entry = matches[idx];

                // inline handicap
                try
                {
                    var inline = await ExtractInlineHcpNoDropdownAsync(row.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First);
                    if (inline is { } h)
                    {
                        var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        if (!string.IsNullOrWhiteSpace(h.one)) sides["1"] = h.one.Trim();
                        if (!string.IsNullOrWhiteSpace(h.two)) sides["2"] = h.two.Trim();
                        var line = NormalizeHcpLine(h.line);
                        if (!string.IsNullOrWhiteSpace(line) && sides.Count > 0) entry.Hcp[line] = sides;
                    }
                }
                catch { }

                // dropdown handicap
                try
                {
                    var r = row.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First;
                    var buttons = r.Locator("button.dropdown-toggle");
                    int btnCount = 0; try { btnCount = await buttons.CountAsync(); } catch { }
                    for (int b = 0; b < btnCount; b++)
                    {
                        var btn = buttons.Nth(b);
                        try
                        {
                            if (!await btn.IsVisibleAsync(new() { Timeout = 350 })) continue;
                            await btn.ScrollIntoViewIfNeededAsync();
                            await btn.ClickAsync(new() { Timeout = 1200 });
                            try { await page.WaitForSelectorAsync(".dropdown-menu.show", new() { Timeout = 900, State = WaitForSelectorState.Visible }); } catch { }
                            var tuples = await ParseNearestTTMenuAsync(page, btn);
                            foreach (var (raw, one, two) in tuples)
                            {
                                var line = NormalizeHcpLine(raw);
                                if (string.IsNullOrWhiteSpace(line)) continue;
                                var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                                if (!string.IsNullOrWhiteSpace(one)) sides["1"] = one.Trim();
                                if (!string.IsNullOrWhiteSpace(two)) sides["2"] = two.Trim();
                                if (sides.Count > 0) entry.Hcp[line] = sides;
                            }
                            // one dropdown per row is enough
                            break;
                        }
                        catch { }
                        finally { try { await btn.ClickAsync(new() { Timeout = 300, Force = true }); } catch { } }
                    }
                }
                catch { }

                matches[idx] = entry;
            }

            // ---------- Build + POST + export ----------
            Console.WriteLine("HK: Building payloads...");
            var eurobetShape = new List<Dictionary<string, object>>();
            foreach (var m in matches)
            {
                var payload = BuildClientPayload(
                    teams: m.Teams,
                    sportLabel: "icehockey",
                    isSoccer: false,
                    baseOdds: m.BaseOdds,
                    ouTotals: m.OUTotals,
                    oneTwoHandicapLines: m.Hcp
                );
                eurobetShape.Add(payload);
            }

            int posted = 0, failed = 0;
            foreach (var payload in eurobetShape)
            {
                    payload["scraped_at_utc"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");

                string teams = payload.TryGetValue("Teams", out var tObj) ? Convert.ToString(tObj) ?? "?" : "?";
                var (ok, respBody) = await PostJsonWithRetryAsync(POST_ENDPOINT, payload);
                if (ok) posted++; else failed++;
                Console.WriteLine($"{(ok ? "✅" : "❌")} [Domusbet HK] {teams} → {respBody}");
                await Task.Delay(250);
            }
            Console.WriteLine($"POST summary [Domusbet HK]: {posted} ok, {failed} failed.");

            var jsonOutput = JsonSerializer.Serialize(
                eurobetShape,
                new JsonSerializerOptions
                {
                    WriteIndented = true,
                    DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                });

            await File.WriteAllTextAsync(fileName, jsonOutput, Encoding.UTF8);
            Console.WriteLine($"\n✅ HK Eurobet-identical JSON exported to {fileName}");
        }


        // === NEW: Ice Hockey 2-phase extractor (1-X-2 → Under/Over) ===
        private static async Task ExtractIceHockeyTwoPhaseAsync(IPage page, string fileName)
        {
            Console.WriteLine("HK: Phase 0 - scanning fixtures list...");
            var matchContainers = page.Locator(".tabellaQuoteSquadre");
            int matchCount = await matchContainers.CountAsync();
            Console.WriteLine($"HK: fixtures found: {matchCount}");
            // NEW: click Under/Over first, then pause (as requested)
            Console.WriteLine("HK: selecting Under/Over macro...");
            var ouSelected = await ClickUnderOverExactAsync(page);
            Console.WriteLine($"HK: Under/Over selected = {ouSelected}");
            await page.WaitForTimeoutAsync(800); // pause


            var matchesList = new List<(string Teams,
                                        Dictionary<string, string> BaseOdds,
                                        Dictionary<string, Dictionary<string, string>> OUTotals)>();


            static async Task<string?> ReadTeamsAsync(ILocator row)
            {
                try
                {
                    var bolds = await row.Locator("p.font-weight-bold").AllInnerTextsAsync();
                    var teams = new List<string>();
                    foreach (var t in bolds)
                    {
                        var cleaned = (t ?? "").Replace('\u00A0', ' ').Trim();
                        if (string.IsNullOrWhiteSpace(cleaned)) continue;
                        var norm = Regex.Replace(cleaned, @"\\s+", " ");
                        if (norm.Equals("vs", StringComparison.OrdinalIgnoreCase)) continue;
                        teams.Add(norm);
                        if (teams.Count == 2) break;
                    }
                    if (teams.Count == 2) return $"{teams[0]} vs {teams[1]}";
                }
                catch { }
                return null;
            }

            // -------- Phase 1: Base 1-X-2 ----------
            Console.WriteLine("HK: Phase 1 - extracting 1-X-2...");
            for (int i = 0; i < matchCount; i++)
            {
                var row = matchContainers.Nth(i);

                // scroll into view
                try
                {
                    await page.EvaluateAsync(@"(index) => {
                const c = document.querySelector('#primo-blocco-sport');
                const items = c?.querySelectorAll('.tabellaQuoteSquadre');
                if (items && items[index]) items[index].scrollIntoView({behavior:'instant', block:'center'});
            }", i);
                    await page.WaitForTimeoutAsync(200);
                }
                catch { }

                var teams = await ReadTeamsAsync(row);
                if (string.IsNullOrWhiteSpace(teams)) continue;

                var baseOdds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                try
                {
                    var grid = row.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First;
                    var cells = grid.Locator(
                        "div.gridInterernaQuotazioni .contenitoreSingolaQuota, " +
                        "div.tabellaQuoteNew .contenitoreSingolaQuota, " +
                        ".gridInterernaQuotazioni .contenitoreSingolaQuota, " +
                        ".tabellaQuoteNew .contenitoreSingolaQuota");

                    int cCount = await cells.CountAsync();
                    for (int j = 0; j < cCount; j++)
                    {
                        var cell = cells.Nth(j);
                        try
                        {
                            string label = (await cell.Locator(".titoloQuotazione").InnerTextAsync()).Trim().ToUpperInvariant();
                            string value = (await cell.Locator(".tipoQuotazione_1").InnerTextAsync()).Trim();

                            // Ice hockey: keep 1 / X / 2
                            if (label is "1" or "X" or "2")
                                if (!baseOdds.ContainsKey(label)) baseOdds[label] = value;
                        }
                        catch { }
                    }
                }
                catch { }

                matchesList.Add((teams!, baseOdds,
                    new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase)));
            }

            // -------- Phase 2: Under/Over ----------
            Console.WriteLine("HK: Phase 2 - clicking Under/Over header and extracting...");
            await DebugLogOuMacrosAsync(page);         // ← log what's present

            // prefer your provided data-id a-606; fallback to text labels
            // NEW — forces the real Under/Over selection
            var okOU = await EnsureOUMacroStrictAsync(page);
            Console.WriteLine($"HK: EnsureOUMacroStrictAsync selected = {okOU}");
            await DebugLogOuMacrosAsync(page);
            if (!okOU)
            {
                Console.WriteLine("HK: WARN — could not select Under/Over; continuing, but O/U may be empty.");
            }
            await page.WaitForTimeoutAsync(200);


            for (int i = 0; i < matchCount; i++)
            {
                var row = matchContainers.Nth(i);

                // scroll into view
                try
                {
                    await page.EvaluateAsync(@"(index) => {
                const c = document.querySelector('#primo-blocco-sport');
                const items = c?.querySelectorAll('.tabellaQuoteSquadre');
                if (items && items[index]) items[index].scrollIntoView({behavior:'instant', block:'center'});
            }", i);
                    await page.WaitForTimeoutAsync(200);
                }
                catch { }

                var teams = await ReadTeamsAsync(row);
                if (string.IsNullOrWhiteSpace(teams)) continue;

                var idx = matchesList.FindIndex(m => m.Teams == teams);
                if (idx < 0) continue;

                var entry = matchesList[idx];
                var ouMap = entry.OUTotals;

                // Inline O/U first
                try
                {
                    var inline = await ExtractInlineOUTotalsAsync(
                        row.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First
                    );
                    if (inline is { } got)
                    {
                        var norm = NormalizeOUTotalLine(got.line);
                        if (!string.IsNullOrWhiteSpace(norm))
                        {
                            var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                            if (!string.IsNullOrWhiteSpace(got.under)) sides["UNDER"] = got.under.Trim();
                            if (!string.IsNullOrWhiteSpace(got.over)) sides["OVER"] = got.over.Trim();
                            if (sides.Count > 0) ouMap[norm] = sides;
                        }
                    }
                }
                catch { }

                // Dropdown near the row, grab all totals
                try
                {
                    var r = row.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First;
                    var btn = r.Locator(".gridInterernaQuotazioni button.dropdown-toggle:not(.dropdown-toggle-no-arrow)").First;

                    if (await btn.IsVisibleAsync(new() { Timeout = 350 }))
                    {
                        await btn.ScrollIntoViewIfNeededAsync();
                        await btn.ClickAsync(new() { Timeout = 1500 });
                        try
                        {
                            await page.WaitForSelectorAsync(".dropdown-menu.show",
                                new() { State = WaitForSelectorState.Visible, Timeout = 900 });
                        }
                        catch { }

                        var tuples = await ParseNearestOUTotalMenuAsync(page, btn);
                        foreach (var (raw, under, over) in tuples)
                        {
                            var line = NormalizeOUTotalLine(raw);
                            if (string.IsNullOrWhiteSpace(line)) continue;
                            var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                            if (!string.IsNullOrWhiteSpace(under)) sides["UNDER"] = under.Trim();
                            if (!string.IsNullOrWhiteSpace(over)) sides["OVER"] = over.Trim();
                            if (sides.Count > 0) ouMap[line] = sides;
                        }

                        // close the menu
                        try { await btn.ClickAsync(new() { Timeout = 300, Force = true }); } catch { }
                    }
                }
                catch { }

                matchesList[idx] = (entry.Teams, entry.BaseOdds, ouMap);
            }

            // -------- Build + POST + export (Eurobet shape) ----------
            Console.WriteLine("HK: Building payloads...");
            var eurobetShape = new List<Dictionary<string, object>>();
            foreach (var m in matchesList)
            {
                var payload = BuildClientPayload(
                    teams: m.Teams,
                    sportLabel: "icehockey",
                    isSoccer: false,
                    baseOdds: m.BaseOdds,
                    ouTotals: m.OUTotals,
                    oneTwoHandicapLines: new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
                );
                eurobetShape.Add(payload);
            }

            int posted = 0, failed = 0;
            foreach (var payload in eurobetShape)
            {
                string teams = payload.TryGetValue("Teams", out var tObj) ? Convert.ToString(tObj) ?? "?" : "?";
                var (ok, respBody) = await PostJsonWithRetryAsync(POST_ENDPOINT, payload);
                if (ok) posted++; else failed++;
                Console.WriteLine($"{(ok ? "✅" : "❌")} [Domusbet HK] {teams} → {respBody}");
                await Task.Delay(250);
            }
            Console.WriteLine($"POST summary [Domusbet HK]: {posted} ok, {failed} failed.");

            var jsonOutput = JsonSerializer.Serialize(
                eurobetShape,
                new JsonSerializerOptions
                {
                    WriteIndented = true,
                    DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                });

            await File.WriteAllTextAsync(fileName, jsonOutput, Encoding.UTF8);
            Console.WriteLine($"\n✅ HK Eurobet-identical JSON exported to {fileName}");
        }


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



        private static async Task ExtractOddsAsync(IPage page, string fileName)
        {
            Console.WriteLine("Extracting odds...");

            var matchesList = new List<MatchData>();
            var matchContainers = page.Locator(".tabellaQuoteSquadre");
            int matchCount = await matchContainers.CountAsync();
            Console.WriteLine("Fixtures loading...");

            int validMatchCount = 0;

            const int DROPDOWN_WAIT_MS = 350;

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
                bool isAmericanFootball = fileName.Contains("Football Americano", StringComparison.OrdinalIgnoreCase)
                                     || fileName.Contains("American Football", StringComparison.OrdinalIgnoreCase)
                                     || fileName.Contains("NFL", StringComparison.OrdinalIgnoreCase);


                bool isSoccer = (
                    fileName.Contains("Calcio", StringComparison.OrdinalIgnoreCase) ||
                    fileName.Contains("Soccer", StringComparison.OrdinalIgnoreCase)
                ) && !isAmericanFootball;


                bool isBasket = fileName.Contains("Pallacanestro", StringComparison.OrdinalIgnoreCase)
                             || fileName.Contains("Basket", StringComparison.OrdinalIgnoreCase);

                bool isTennis = fileName.Contains("Tennis", StringComparison.OrdinalIgnoreCase);

                // ADD these flags next to isSoccer / isBasket / isTennis:
                bool isRugby = fileName.Contains("Rugby", StringComparison.OrdinalIgnoreCase);


                bool isBaseball = fileName.Contains("Baseball", StringComparison.OrdinalIgnoreCase);

                bool isIceHockey = fileName.Contains("Hockey su ghiaccio", StringComparison.OrdinalIgnoreCase)
                                || fileName.Contains("Ice Hockey", StringComparison.OrdinalIgnoreCase)
                                || fileName.Contains("Ice-Hockey", StringComparison.OrdinalIgnoreCase)
                                || fileName.Contains("Hockey", StringComparison.OrdinalIgnoreCase);

                // ===== ADD THIS EARLY INSIDE ExtractOddsAsync(...) AFTER sport flags are computed =====
                if (fileName.Contains("Football Americano", StringComparison.OrdinalIgnoreCase) ||
                    fileName.Contains("American Football", StringComparison.OrdinalIgnoreCase) ||
                    fileName.Contains("NFL", StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine("→ American Football detected: running three-phase (1-X-2 → U/O → Handicap) extractor...");
                    await ExtractAmericanFootballThreePhaseAsync(page, fileName);
                    return; // do not run the generic per-row loop for AF
                }

                // [ADD START — Baseball 3-phase trigger]
                if (fileName.Contains("Baseball", StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine("→ Baseball detected: running three-phase (1-X-2 → U/O → Handicap) extractor...");
                    await ExtractBaseballThreePhaseAsync(page, fileName);
                    return; // do not run the generic per-row loop for Baseball
                }
                // [ADD END — Baseball 3-phase trigger]

                // [ADD — Ice Hockey 2-phase trigger]
                // [REPLACE the 2-phase hockey trigger with this 3-step flow]
                if (fileName.Contains("Hockey su ghiaccio", StringComparison.OrdinalIgnoreCase) ||
                    fileName.Contains("Ice Hockey", StringComparison.OrdinalIgnoreCase) ||
                    fileName.Contains("Ice-Hockey", StringComparison.OrdinalIgnoreCase) ||
                    fileName.Contains("Hockey", StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine("→ Ice Hockey: 1-X-2 → Under/Over → T/T Handicap …");
                    await ExtractIceHockeyThreeStepAsync(page, fileName);
                    return; // don't run the generic per-row loop
                }





                // === RUGBY: make sure handicap grid is visible before reading odds in this row ===




                // FAST SKIP GUARD
                bool likelyHasGrid = false;
                bool hasDropdowns = false;
                try
                {
                    var row = match.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First;

                    var probeCount = await row.Locator(
                        "div.gridInterernaQuotazioni .contenitoreSingolaQuota .tipoQuotazione_1, " +
                        "div.tabellaQuoteNew .contenitoreSingolaQuota .tipoQuotazione_1, " +
                        ".gridInterernaQuotazioni .contenitoreSingolaQuota .tipoQuotazione_1, " +
                        ".tabellaQuoteNew .contenitoreSingolaQuota .tipoQuotazione_1"
                    ).CountAsync();

                    likelyHasGrid = probeCount > 0;
                    hasDropdowns = await row.Locator("button.dropdown-toggle").CountAsync() > 0;
                }
                catch { }

                if (!likelyHasGrid && !hasDropdowns)
                {
                    Console.WriteLine("No visible odds grid and no dropdowns; skipping fast.");
                    // still add to list (original Domus structure)
                    matchesList.Add(new MatchData
                    {
                        Teams = teamNames,
                        Odds = new Dictionary<string, string>(),
                        TTPlusHandicap = null,
                        OUTotals = null
                    });
                    continue;
                }
                // For Rugby, ensure the grid is on 1-X-2 BEFORE reading base odds
                if (isRugby)
                {
                    await EnsureRugbyOneXTwoViewAsync(page);
                    await page.WaitForTimeoutAsync(150);
                }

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

                                if (isSoccer || isRugby)
                                {
                                    // Soccer & Rugby: keep 1 / X / 2 plus any other grid markets present
                                    odds[label] = value;
                                }
                                // [REPLACE START — base-odds filter to allow X for Ice Hockey]
                                else if (isAmericanFootball || isBaseball || isBasket || isTennis)
                                {
                                    // Keep match-winner only (1/2)
                                    if (label.Equals("1", StringComparison.OrdinalIgnoreCase) ||
                                        label.Equals("2", StringComparison.OrdinalIgnoreCase))
                                    {
                                        if (!odds.ContainsKey(label)) odds[label] = value;
                                    }
                                }
                                else if (isIceHockey)
                                {
                                    // Ice Hockey: keep 1 / X / 2
                                    if (label.Equals("1", StringComparison.OrdinalIgnoreCase) ||
                                        label.Equals("X", StringComparison.OrdinalIgnoreCase) ||
                                        label.Equals("2", StringComparison.OrdinalIgnoreCase))
                                    {
                                        if (!odds.ContainsKey(label)) odds[label] = value;
                                    }
                                }
                                // [REPLACE END — base-odds filter to allow X for Ice Hockey]

                                else
                                {
                                    // default fallback (safe)
                                    if (label.Equals("1", StringComparison.OrdinalIgnoreCase) ||
                                        label.Equals("2", StringComparison.OrdinalIgnoreCase))
                                    {
                                        if (!odds.ContainsKey(label)) odds[label] = value;
                                    }
                                }

                            }
                            catch { }
                        }
                    }

                    // Fallback probe via DOM evaluate if grid existed but loop found nothing
                    if (odds.Count == 0 && likelyHasGrid)
                    {
                        try
                        {
                            string json = await rowForOdds.EvaluateAsync<string>(@"(root) => {
                        const T = s => (s||'').toString().trim();
                        const out = {};
                        const sel = [
                          'div.gridInterernaQuotazioni .contenitoreSingolaQuota',
                          'div.tabellaQuoteNew .contenitoreSingolaQuota',
                          '.gridInterernaQuotazioni .contenitoreSingolaQuota',
                          '.tabellaQuoteNew .contenitoreSingolaQuota'
                        ];
                        const nodes = [];
                        sel.forEach(s => nodes.push(...root.querySelectorAll(s)));
                        for (const n of nodes) {
                          const k = T(n.querySelector('.titoloQuotazione')?.textContent);
                          const v = T(n.querySelector('.tipoQuotazione_1')?.textContent);
                          if (k && v) out[k] = v;
                        }
                        return JSON.stringify(out);
                    }");

                            using var doc = JsonDocument.Parse(json);
                            foreach (var kv in doc.RootElement.EnumerateObject())
                            {
                                var k = kv.Name;
                                var v = kv.Value.GetString() ?? "";
                                if (string.IsNullOrWhiteSpace(k) || string.IsNullOrWhiteSpace(v)) continue;

                                if (isSoccer || isRugby)
                                {
                                    odds[k] = v;
                                }
                                else if (isAmericanFootball || isBaseball || isIceHockey || isBasket || isTennis)
                                {
                                    if (k.Equals("1", StringComparison.OrdinalIgnoreCase) || k.Equals("2", StringComparison.OrdinalIgnoreCase))
                                        if (!odds.ContainsKey(k)) odds[k] = v;
                                }

                            }
                        }
                        catch { }
                    }

                    // Soccer alias normalization
                    if (isSoccer)
                    {
                        if (odds.TryGetValue("GOL", out var g) && !odds.ContainsKey("GOAL")) odds["GOAL"] = g;
                        if (odds.TryGetValue("NOGOL", out var ng) && !odds.ContainsKey("NOGOAL")) odds["NOGOAL"] = ng;
                    }
                    // Rugby alias normalization: ensure DRAW is stored under canonical "X"
                    if (isRugby && odds.Count > 0)
                    {
                        // find a key that effectively means "draw"
                        string? drawKey = odds.Keys.FirstOrDefault(k =>
                            k.Equals("X", StringComparison.OrdinalIgnoreCase) ||
                            System.Text.RegularExpressions.Regex.IsMatch(k, @"^\s*X(\b|[^A-Za-z0-9_])", RegexOptions.IgnoreCase) ||
                            k.Equals("PAREGGIO", StringComparison.OrdinalIgnoreCase) ||
                            k.Contains("PAREGGIO", StringComparison.OrdinalIgnoreCase) ||
                            k.Equals("DRAW", StringComparison.OrdinalIgnoreCase) ||
                            k.Contains("DRAW", StringComparison.OrdinalIgnoreCase) ||
                            k.Equals("PARI", StringComparison.OrdinalIgnoreCase) ||       // occasional vendor variant
                            k.Contains("PARI", StringComparison.OrdinalIgnoreCase)
                        );

                        if (drawKey != null)
                        {
                            // write under canonical "X" so BuildClientPayload can pick it up
                            if (!odds.ContainsKey("X"))
                                odds["X"] = odds[drawKey];
                        }
                    }

                    // Ensure a fuller soccer set if we missed a few labels
                    if (isSoccer && odds.Count > 0)
                    {
                        string[] wanted = { "1", "X", "2", "1X", "12", "X2", "UNDER", "OVER", "GOAL", "NOGOAL", "GOL", "NOGOL" };
                        var need = wanted.Where(k => !odds.ContainsKey(k)).ToArray();
                        if (need.Length > 0)
                        {
                            try
                            {
                                string json = await rowForOdds.EvaluateAsync<string>(@"(root, wanted) => {
                            const WANT = new Set((wanted||[]).map(s => (s||'').toString().trim().toUpperCase()));
                            const out = {};
                            const nodes = root.querySelectorAll('div.tabellaQuoteNew .contenitoreSingolaQuota, div.gridInterernaQuotazioni .contenitoreSingolaQuota');
                            for (const n of nodes) {
                                const k = (n.querySelector('.titoloQuotazione')?.textContent || '').trim().toUpperCase();
                                const v = (n.querySelector('.tipoQuotazione_1')?.textContent || '').trim();
                                if (!k || !v) continue;
                                if (WANT.has(k)) out[k] = v;
                            }
                            return JSON.stringify(out);
                        }", need);

                                using var ensure = JsonDocument.Parse(json);
                                foreach (var kv in ensure.RootElement.EnumerateObject())
                                {
                                    var k = kv.Name;
                                    var v = kv.Value.GetString() ?? "";
                                    if (!string.IsNullOrWhiteSpace(v) && !odds.ContainsKey(k))
                                        odds[k] = v;
                                }

                                if (odds.TryGetValue("GOL", out var g2) && !odds.ContainsKey("GOAL")) odds["GOAL"] = g2;
                                if (odds.TryGetValue("NOGOL", out var ng2) && !odds.ContainsKey("NOGOAL")) odds["NOGOAL"] = ng2;
                            }
                            catch { }
                        }
                    }
                }
                catch { }

                var hcp = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
                var ou = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

                // OLD SCRAPER BEHAVIOR — keep flags separate and run the same block for Tennis and Basketball
                bool doTennisExtractions = isTennis;
                bool doBasketExtractions = isBasket;



                if (doTennisExtractions || doBasketExtractions)
                {
                    var row = match.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First;
                    var buttons = row.Locator("button.dropdown-toggle");
                    int btnCount = 0; try { btnCount = await buttons.CountAsync(); } catch { }

                    static async Task CloseMenuAsync(ILocator btn)
                    { try { await btn.ClickAsync(new() { Force = true, Timeout = 300 }); } catch { } }

                    if (btnCount >= 1)
                    {
                        var btnOU = buttons.Nth(0);
                        try
                        {
                            if (await btnOU.IsEnabledAsync(new() { Timeout = 250 }))
                            {
                                await btnOU.ScrollIntoViewIfNeededAsync();
                                await btnOU.ClickAsync(new() { Timeout = 500 });
                                try { await page.WaitForSelectorAsync(".dropdown-menu.show .lista-quote", new() { State = WaitForSelectorState.Visible, Timeout = DROPDOWN_WAIT_MS }); } catch { }
                                await page.WaitForTimeoutAsync(80);

                                var ouTuples = await ParseNearestOUTotalMenuAsync(page, btnOU);
                                if (ouTuples != null && ouTuples.Count > 0)
                                {
                                    foreach (var (raw, under, over) in ouTuples)
                                    {
                                        var line = NormalizeOUTotalLine(raw);
                                        if (string.IsNullOrWhiteSpace(line)) continue;
                                        var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                                        if (!string.IsNullOrWhiteSpace(under)) sides["UNDER"] = under.Trim();
                                        if (!string.IsNullOrWhiteSpace(over)) sides["OVER"] = over.Trim();
                                        if (sides.Count > 0) ou[line] = sides;
                                    }
                                }
                                else
                                {
                                    var ttTuples = await ParseNearestTTMenuAsync(page, btnOU);
                                    if (ttTuples != null && ttTuples.Count > 0)
                                    {
                                        foreach (var (raw, one, two) in ttTuples)
                                        {
                                            var line = NormalizeHcpLine(raw);
                                            if (string.IsNullOrWhiteSpace(line)) continue;
                                            var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                                            if (!string.IsNullOrWhiteSpace(one)) sides["1"] = one.Trim();
                                            if (!string.IsNullOrWhiteSpace(two)) sides["2"] = two.Trim();
                                            if (sides.Count > 0) hcp[line] = sides;
                                        }
                                    }
                                }
                                await CloseMenuAsync(btnOU);
                            }
                        }
                        catch { }
                    }

                    if (btnCount >= 2)
                    {
                        var btnTT = buttons.Nth(1);
                        try
                        {
                            if (await btnTT.IsEnabledAsync(new() { Timeout = 250 }))
                            {
                                await btnTT.ScrollIntoViewIfNeededAsync();
                                await btnTT.ClickAsync(new() { Timeout = 500 });
                                try { await page.WaitForSelectorAsync(".dropdown-menu.show .lista-quote.colonne-3, .dropdown-menu.show .lista-quote", new() { State = WaitForSelectorState.Visible, Timeout = DROPDOWN_WAIT_MS }); } catch { }
                                await page.WaitForTimeoutAsync(80);

                                var ttTuples = await ParseNearestTTMenuAsync(page, btnTT);
                                if (ttTuples != null && ttTuples.Count > 0)
                                {
                                    foreach (var (raw, one, two) in ttTuples)
                                    {
                                        var line = NormalizeHcpLine(raw);
                                        if (string.IsNullOrWhiteSpace(line)) continue;
                                        var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                                        if (!string.IsNullOrWhiteSpace(one)) sides["1"] = one.Trim();
                                        if (!string.IsNullOrWhiteSpace(two)) sides["2"] = two.Trim();
                                        if (sides.Count > 0) hcp[line] = sides;
                                    }
                                }
                                else
                                {
                                    var ouTuples = await ParseNearestOUTotalMenuAsync(page, btnTT);
                                    if (ouTuples != null && ouTuples.Count > 0)
                                    {
                                        foreach (var (raw, under, over) in ouTuples)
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
                                await CloseMenuAsync(btnTT);
                            }
                        }
                        catch { }
                    }
                }

                // === NEW: sport-specific enrichments (dropdown / inline) ===
                // === NEW: sport-specific enrichments (dropdown / inline) ===
                try
                {
                    if (isRugby)
                    {
                        // Re-ensure macro is active in case the page scrolled and re-rendered
                        await EnsureRugbyHandicapViewAsync(page);

                        // 1) Handicap: collect inline + dropdown lines near this row
                        await EnrichRugbyHandicapInRowAsync(page, match, hcp);

                        // 2) O/U: keep your existing Rugby totals extraction
                        await EnrichRugbyOUAsync(page, match, ou);
                    }
                    else if (isAmericanFootball)
                    {
                        // Handicap first (gives you many lines), then O/U lines
                        await EnrichAmericanFootballHandicapInRowAsync(page, match, hcp);
                        await EnrichAmericanFootballOUInRowAsync(page, match, ou);
                    }
                    else if (isBaseball)
                    {
                        await EnrichBaseballHandicapInRowAsync(page, match, hcp);
                    }
                    else if (isIceHockey)
                    {
                        await EnrichIceHockeyOUInRowAsync(page, match, ou);
                        await EnrichIceHockeyHandicapInRowAsync(page, match, hcp);
                    }
                    else if (isBasket)
                    {
                        // ✅ ensure O/U lines are captured for basketball too
                        await EnrichBasketballOUInRowAsync(page, match, ou);
                        await EnrichBasketballHandicapInRowAsync(page, match, hcp);
                    }
                    else if (isSoccer)
                    {
                        // Collect inline-selected O/U and any dropdown O/U lines for soccer
                        await EnrichSoccerOUAsync(page, match, ou);
                    }


                }
                catch { /* non-fatal: keep going */ }





                // LOG
                string baseOdds = odds.Count > 0 ? string.Join(" | ", odds.Select(o => $"{o.Key}: {o.Value}")) : "No odds available";
                string hcpSummary = BuildHcpSummary(hcp);
                string ouSummary = BuildOUSummary(ou);

                Console.WriteLine($"Match: {teamNames}");
                Console.WriteLine(
                    "Odds: " + baseOdds +
                    (string.IsNullOrWhiteSpace(ouSummary) ? "" : $" | O/U: {ouSummary}") +
                    (string.IsNullOrWhiteSpace(hcpSummary) ? " | T/T + Handicap: -" : $" | T/T + Handicap: {hcpSummary}")
                );

                // SNAPSHOT before storing (avoid later mutations)
                var oddsSnap = new Dictionary<string, string>(odds);

                var hcpSnap = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in hcp)
                    hcpSnap[kv.Key] = new Dictionary<string, string>(kv.Value, StringComparer.OrdinalIgnoreCase);

                var ouSnap = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in ou)
                    ouSnap[kv.Key] = new Dictionary<string, string>(kv.Value, StringComparer.OrdinalIgnoreCase);

                matchesList.Add(new MatchData
                {
                    Teams = teamNames,
                    Odds = oddsSnap,
                    TTPlusHandicap = hcpSnap,   // kept for logs/debug; NOT emitted in JSON (see projection below)
                    OUTotals = ouSnap           // kept for logs/debug; NOT emitted in JSON (see projection below)
                });
            }

            Console.WriteLine($"\n Fixtures loaded: {validMatchCount} matches found.");

            // === Eurobet-identical master JSON ===
            // === Eurobet-identical master JSON ===
            var eurobetShape = new List<Dictionary<string, object>>();

            foreach (var m in matchesList)
            {
                bool isAmericanFootball =
                    fileName.Contains("Football Americano", StringComparison.OrdinalIgnoreCase) ||
                    fileName.Contains("American Football", StringComparison.OrdinalIgnoreCase) ||
                    fileName.Contains("NFL", StringComparison.OrdinalIgnoreCase);

                bool isSoccer =
                    !isAmericanFootball && (fileName.Contains("Calcio", StringComparison.OrdinalIgnoreCase) ||
                                            fileName.Contains("Soccer", StringComparison.OrdinalIgnoreCase));

                bool isBasket =
                    fileName.Contains("Pallacanestro", StringComparison.OrdinalIgnoreCase) ||
                    fileName.Contains("Basket", StringComparison.OrdinalIgnoreCase);

                bool isTennis = fileName.Contains("Tennis", StringComparison.OrdinalIgnoreCase);
                bool isRugby = fileName.Contains("Rugby", StringComparison.OrdinalIgnoreCase);
                bool isBaseball = fileName.Contains("Baseball", StringComparison.OrdinalIgnoreCase);
                bool isIceHockey =
                    fileName.Contains("Hockey su ghiaccio", StringComparison.OrdinalIgnoreCase) ||
                    fileName.Contains("Ice Hockey", StringComparison.OrdinalIgnoreCase) ||
                    fileName.Contains("Ice-Hockey", StringComparison.OrdinalIgnoreCase) ||
                    fileName.Contains("Hockey", StringComparison.OrdinalIgnoreCase);

                string sportLabel =
                    isAmericanFootball ? "americanfootball" :
                    isSoccer ? "soccer" :
                    isBasket ? "basket" :
                    isTennis ? "tennis" :
                    isRugby ? "rugby" :
                    isBaseball ? "baseball" :
                    isIceHockey ? "icehockey" : "other";

                var payloadObj = BuildClientPayload(
                  teams: m.Teams,
                  sportLabel: sportLabel,
                  isSoccer: isSoccer,
                  //isRugby: isRugby, // NEW
                  baseOdds: m.Odds ?? new Dictionary<string, string>(),
                  ouTotals: m.OUTotals ?? new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase),
                  oneTwoHandicapLines: m.TTPlusHandicap ?? new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
              );


                eurobetShape.Add(payloadObj);
            }



            // === POST to DB (Eurobet-shaped payloads) ===
        // === POST to DB (Eurobet-shaped payloads) ===
int posted = 0, failed = 0;
foreach (var payload in eurobetShape)
{
    // 🔒 Belt & suspenders: if this is Rugby, stamp the same ISO UTC used by Basketball
    if (payload.TryGetValue("sport", out var sportObj) &&
        string.Equals(Convert.ToString(sportObj), "rugby", StringComparison.OrdinalIgnoreCase))
    {
        payload["scraped_at_utc"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
    }

    // (Optional but handy) If key is still somehow missing, add it unconditionally
    if (!payload.ContainsKey("scraped_at_utc"))
    {
        payload["scraped_at_utc"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
    }

    string teams = payload.TryGetValue("Teams", out var tObj) ? Convert.ToString(tObj) ?? "?" : "?";
    var (ok, respBody) = await PostJsonWithRetryAsync(POST_ENDPOINT, payload);
    if (ok) posted++; else failed++;
    Console.WriteLine($"{(ok ? "✅" : "❌")} [Domusbet] {teams} → {respBody}");
    await Task.Delay(250); // be nice to the endpoint
}

            Console.WriteLine($"POST summary [Domusbet]: {posted} ok, {failed} failed.");

            // keep your JSON export
            var jsonOutput = JsonSerializer.Serialize(
                eurobetShape,
                new JsonSerializerOptions
                {
                    WriteIndented = true,
                    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                });

            await File.WriteAllTextAsync(fileName, jsonOutput, Encoding.UTF8);
            Console.WriteLine($"\n✅ Eurobet-identical JSON exported to {fileName}");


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
        private static async Task EnrichRugbyOUAsync(IPage page, ILocator matchRow, Dictionary<string, Dictionary<string, string>> ou)
        {
            var row = matchRow.Locator("xpath=ancestor::div[contains(@class,'contenitoreRiga')]").First;

            // 1) Inline O/U (selected line visible in grid)
            var inline = await ExtractInlineOUTotalsAsync(row);
            if (inline is { } gotInline)
            {
                var sides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (!string.IsNullOrWhiteSpace(gotInline.under)) sides["UNDER"] = gotInline.under;
                if (!string.IsNullOrWhiteSpace(gotInline.over)) sides["OVER"] = gotInline.over;
                if (sides.Count > 0) ou[NormalizeOUTotalLine(gotInline.line)] = sides;
            }

            // 2) Dropdown O/U (if present) → collect all lines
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

        // --- Basketball: Handicap (1/2) for current row ---
        // ===== REPLACE ENTIRE METHOD: EnrichBasketballHandicapInRowAsync(...) =====
        private static async Task EnrichBasketballHandicapInRowAsync(IPage page, ILocator matchRow, Dictionary<string, Dictionary<string, string>> hcp)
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
                    if (tuples.Count == 0) continue;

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

        // --- Basketball: O/U for current row ---
        // ===== REPLACE ENTIRE METHOD: EnrichBasketballOUInRowAsync(...) =====
        private static async Task EnrichBasketballOUInRowAsync(IPage page, ILocator matchRow, Dictionary<string, Dictionary<string, string>> ou)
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
        private static async Task<(string line, string under, string over)?> ExtractInlineOUTotalsAsync(ILocator rowContainer)
        {
            try
            {
                var lineSpan = rowContainer.Locator(".gridInterernaQuotazioni span.uo-selezionato");
                if (!await lineSpan.IsVisibleAsync(new() { Timeout = 400 })) return null;

                var rawLine = (await lineSpan.InnerTextAsync())?.Trim() ?? "";
                var line = NormalizeOUTotalLine(rawLine);
                if (string.IsNullOrWhiteSpace(line)) return null;

                var cells = rowContainer.Locator(".gridInterernaQuotazioni .contenitoreSingolaQuota");
                int count = 0; try { count = await cells.CountAsync(); } catch { }
                if (count == 0) return null;

                string u = "", o = "";
                for (int i = 0; i < count; i++)
                {
                    try
                    {
                        var cell = cells.Nth(i);
                        var lab = ((await cell.Locator(".titoloQuotazione").InnerTextAsync()) ?? "").Trim().ToUpperInvariant();
                        var val = ((await cell.Locator(".tipoQuotazione_1").InnerTextAsync()) ?? "").Trim();
                        if (lab == "UNDER" && string.IsNullOrEmpty(u)) u = val;
                        else if (lab == "OVER" && string.IsNullOrEmpty(o)) o = val;
                    }
                    catch { }
                }

                if (string.IsNullOrWhiteSpace(u) && string.IsNullOrWhiteSpace(o)) return null;
                return (line, u, o);
            }
            catch { return null; }
        }

        // Extract inline selected Handicap (no dropdown arrow) for current row
        private static async Task<(string line, string one, string two)?> ExtractInlineHcpNoDropdownAsync(ILocator rowContainer)
        {
            try
            {
                var btnNoArrow = rowContainer.Locator(".gridInterernaQuotazioni > button.dropdown-toggle-no-arrow");
                if (!await btnNoArrow.IsVisibleAsync(new() { Timeout = 400 })) return null;

                var lineSpan = btnNoArrow.Locator("span.uo-selezionato");
                if (!await lineSpan.IsVisibleAsync(new() { Timeout = 400 })) return null;

                var rawLine = (await lineSpan.InnerTextAsync())?.Trim() ?? "";
                var line = NormalizeHcpLine(rawLine);
                if (string.IsNullOrWhiteSpace(line)) return null;

                var cells = rowContainer.Locator(".gridInterernaQuotazioni .contenitoreSingolaQuota");
                int count = 0; try { count = await cells.CountAsync(); } catch { }
                if (count == 0) return null;

                string one = "", two = "";
                for (int i = 0; i < count; i++)
                {
                    try
                    {
                        var cell = cells.Nth(i);
                        var lab = ((await cell.Locator(".titoloQuotazione").InnerTextAsync()) ?? "").Trim().ToUpperInvariant();
                        var val = ((await cell.Locator(".tipoQuotazione_1").InnerTextAsync()) ?? "").Trim();
                        if (lab == "1" && string.IsNullOrEmpty(one)) one = val;
                        else if (lab == "2" && string.IsNullOrEmpty(two)) two = val;
                    }
                    catch { }
                }

                if (string.IsNullOrWhiteSpace(one) && string.IsNullOrWhiteSpace(two)) return null;
                return (line, one, two);
            }
            catch { return null; }
        }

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
