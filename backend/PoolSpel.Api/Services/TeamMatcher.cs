using System.Globalization;
using System.Text;

namespace PoolSpel.Api.Services;

/// <summary>
/// Matchar lagnamn mellan källor ("Nottingham" hos Svenska Spel/Kambi ↔ "Nott'm Forest"
/// hos football-data.co.uk). Namnen normaliseras (gemener, utan accenter och skiljetecken,
/// vanliga förkortningar utskrivna, "FC"/"AFC" m.fl. borttagna) och jämförs ord för ord.
/// </summary>
public static class TeamMatcher
{
    /// <summary>Namn som inte går att härleda ord för ord: normaliserat namn → namn hos football-data.</summary>
    private static readonly Dictionary<string, string> Aliases = new()
    {
        ["nottingham"] = "Nott'm Forest",
        ["nottingham forest"] = "Nott'm Forest",
        ["nottm forest"] = "Nott'm Forest",
        ["atletico madrid"] = "Ath Madrid",
        ["atletico"] = "Ath Madrid",
        ["athletic club"] = "Ath Bilbao",
        ["sporting lissabon"] = "Sp Lisbon",
        ["sporting lisbon"] = "Sp Lisbon",
        ["sporting"] = "Sp Lisbon",
        ["sporting cp"] = "Sp Lisbon",
        ["psg"] = "Paris SG",
        ["paris saint germain"] = "Paris SG",
        ["monchengladbach"] = "M'gladbach",
        ["borussia monchengladbach"] = "M'gladbach",
        ["gladbach"] = "M'gladbach",
        ["royale union saint gilloise"] = "St. Gilloise",
        ["royale union sg"] = "St. Gilloise",
        ["union saint gilloise"] = "St. Gilloise",
        ["union sg"] = "St. Gilloise",
        ["sheffield w"] = "Sheffield Weds",
        ["sheffield u"] = "Sheffield United",
        ["espanyol"] = "Espanol",
        ["bayern"] = "Bayern Munich",
        ["bayern munchen"] = "Bayern Munich",
        ["eintracht frankfurt"] = "Ein Frankfurt",
        ["frankfurt"] = "Ein Frankfurt",
        ["inter milan"] = "Inter",
        ["internazionale"] = "Inter",
        ["wolverhampton"] = "Wolves",
        ["wolverhampton wanderers"] = "Wolves",
        ["queens park rangers"] = "QPR",
        ["mk dons"] = "Milton Keynes Dons",
        ["nec"] = "Nijmegen",
        ["nec nijmegen"] = "Nijmegen",
        ["olympiacos"] = "Olympiakos",
        ["psv"] = "PSV Eindhoven",
        ["az"] = "AZ Alkmaar",
        ["leverkusen"] = "Leverkusen",
        ["bayer leverkusen"] = "Leverkusen",
        ["rb leipzig"] = "RB Leipzig",
        ["leipzig"] = "RB Leipzig",
        ["hellas verona"] = "Verona",
        ["deportivo la coruna"] = "La Coruna",
        ["deportivo a coruna"] = "La Coruna",
        ["dep la coruna"] = "La Coruna",
        ["vitoria guimaraes"] = "Guimaraes",
        ["saint etienne"] = "St Etienne",
        ["brighton hove albion"] = "Brighton",
        ["oh leuven"] = "Oud-Heverlee Leuven",
    };

    /// <summary>Förkortningar som skrivs ut så att båda källorna får samma ord.</summary>
    private static readonly Dictionary<string, string> TokenMap = new()
    {
        ["utd"] = "united", ["man"] = "manchester", ["weds"] = "wednesday", ["rvs"] = "rovers",
        ["ath"] = "athletic", ["sp"] = "sporting", ["st"] = "saint", ["sint"] = "saint", ["sth"] = "south",
        ["munchen"] = "munich",
    };

    /// <summary>Ord som inte säger något om vilket lag det är.</summary>
    private static readonly HashSet<string> StopTokens =
    [
        "fc", "afc", "cf", "sc", "cd", "ac", "as", "sk", "kaa", "ss", "ssc", "us", "if", "ff", "bk", "fk",
        "sv", "tsg", "vfb", "vfl", "rc", "rcd", "ud", "sd", "club", "de", "la", "a", "the", "1",
    ];

    public static string Normalize(string name)
    {
        var decomposed = name.Trim().ToLowerInvariant()
            .Replace("ø", "o").Replace("æ", "ae").Replace("ß", "ss").Replace("ı", "i")
            .Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (var c in decomposed)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(c);
            if (cat == UnicodeCategory.NonSpacingMark || c is '\'' or '’' or '.') continue;
            sb.Append(char.IsLetterOrDigit(c) ? c : ' ');
        }
        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    public static List<string> Tokens(string name) =>
        Normalize(name).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(t => TokenMap.GetValueOrDefault(t, t))
            .Where(t => !StopTokens.Contains(t))
            .ToList();

    /// <summary>Vanliga ord som inte räcker som enda gemensamma ord ("Manchester United" ≠ "Sheffield United").</summary>
    private static readonly HashSet<string> GenericTokens =
    [
        "united", "city", "town", "rovers", "athletic", "county", "real", "sporting", "wanderers", "albion",
        "saint", "inter", "racing", "deportivo", "olympique", "borussia", "hotspur", "rangers", "dynamo",
    ];

    /// <summary>Byter ut kända alias mot football-data-namnet.</summary>
    public static string Canonical(string name) =>
        Aliases.TryGetValue(Normalize(name), out var alias) ? alias : name;

    /// <summary>Likhet 0–1 mellan ett efterfrågat namn och ett kandidatnamn.</summary>
    public static double Score(string query, string candidate)
    {
        // Alias på båda sidor: källor som skriver ut hela namnet ("Borussia Monchengladbach")
        // ska matcha även när frågan förkortas till football-datas namn ("M'gladbach").
        var q = Tokens(Canonical(query));
        var c = Tokens(Canonical(candidate));
        if (q.Count == 0 || c.Count == 0) return 0;
        if (q.SequenceEqual(c)) return 1.0;

        var used = new bool[c.Count];
        int matches = 0, distinctive = 0;
        foreach (var t in q)
        {
            for (int i = 0; i < c.Count; i++)
            {
                if (used[i] || !Similar(t, c[i])) continue;
                used[i] = true;
                matches++;
                if (!GenericTokens.Contains(t)) distinctive++;
                break;
            }
        }
        // Minst ett utmärkande ord måste stämma
        return distinctive == 0 ? 0 : 2.0 * matches / (q.Count + c.Count);
    }

    private static bool Similar(string a, string b)
    {
        if (a == b) return true;
        // "peterboro" ↔ "peterborough", "brom" ↔ "bromwich"
        if (Math.Min(a.Length, b.Length) >= 4 && (a.StartsWith(b, StringComparison.Ordinal) || b.StartsWith(a, StringComparison.Ordinal)))
            return true;
        // Stavningsvarianter: "olympiakos" ↔ "olympiacos"
        return Math.Min(a.Length, b.Length) >= 5 && Math.Abs(a.Length - b.Length) <= 1 && EditDistance(a, b) <= 1;
    }

    private static int EditDistance(string a, string b)
    {
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (int j = 1; j <= b.Length; j++)
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }
}
