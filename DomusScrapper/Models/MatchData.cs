using System;
using System.Collections.Generic;
using Microsoft.Playwright;

namespace DomusScrapper
{
    public class MatchData
{
    public string Teams { get; set; }

    // 🔴 ADD THIS

    
    public ILocator Row { get; set; }

    public Dictionary<string, string> Odds { get; set; }
        = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, Dictionary<string, string>> TTPlusHandicap { get; set; }
        = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, Dictionary<string, string>> OUTotals { get; set; }
        = new(StringComparer.OrdinalIgnoreCase);

    // Basket
public Dictionary<
    string,
    Dictionary<
        string,
        Dictionary<
            string,
            Dictionary<string, string>
        >
    >
> GiocatoreBasket { get; set; }
    = new(StringComparer.OrdinalIgnoreCase);

    // Soccer
    public Dictionary<string, Dictionary<string, Dictionary<string, Dictionary<string, string>>>> GiocatoreCalcio { get; set; }
        = new(StringComparer.OrdinalIgnoreCase);

        
}
}
