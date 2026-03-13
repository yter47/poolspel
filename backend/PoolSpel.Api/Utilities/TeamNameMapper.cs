namespace PoolSpel.Api.Utilities;

/// <summary>
/// Normaliserar lagnamn från Svenska Spels API till API-Footballs namnformat.
/// Svenska Spels API använder ofta förkortade eller lokaliserade lagnamn.
/// </summary>
public static class TeamNameMapper
{
    private static readonly Dictionary<string, string> Mappings = new(StringComparer.OrdinalIgnoreCase)
    {
        // Premier League
        { "Man United", "Manchester United" },
        { "Man City", "Manchester City" },
        { "Man Utd", "Manchester United" },
        { "Spurs", "Tottenham" },
        { "Tottenham Hotspur", "Tottenham" },
        { "Wolves", "Wolverhampton" },
        { "Wolverhampton Wanderers", "Wolverhampton" },
        { "Brighton", "Brighton & Hove Albion" },
        { "West Ham", "West Ham United" },
        { "Leicester", "Leicester City" },
        { "Newcastle", "Newcastle United" },
        { "Nottm Forest", "Nottingham Forest" },
        { "Nott'm Forest", "Nottingham Forest" },
        // La Liga
        { "Atletico", "Atletico Madrid" },
        { "Atlético", "Atletico Madrid" },
        { "Atlético Madrid", "Atletico Madrid" },
        { "Betis", "Real Betis" },
        { "Sociedad", "Real Sociedad" },
        { "Celta Vigo", "Celta de Vigo" },
        // Serie A
        { "Inter", "Inter Milan" },
        { "AC Milan", "Milan" },
        { "Juve", "Juventus" },
        // Bundesliga
        { "Dortmund", "Borussia Dortmund" },
        { "B. Dortmund", "Borussia Dortmund" },
        { "Gladbach", "Borussia Mönchengladbach" },
        { "Bayern", "Bayern Munich" },
        { "Bayern München", "Bayern Munich" },
        // Ligue 1
        { "PSG", "Paris Saint-Germain" },
        { "Paris SG", "Paris Saint-Germain" },
        // Allsvenskan
        { "Djurgården", "Djurgarden" },
        { "Malmö FF", "Malmö FF" },
        { "Hammarby", "Hammarby IF" },
        { "AIK", "AIK" },
        { "IFK Göteborg", "IFK Göteborg" },
    };

    /// <summary>
    /// Normaliserar ett lagnamn från Svenska Spels format till API-Footballs format.
    /// </summary>
    public static string Normalize(string teamName)
    {
        if (string.IsNullOrWhiteSpace(teamName)) return teamName;
        return Mappings.TryGetValue(teamName.Trim(), out var mapped) ? mapped : teamName.Trim();
    }
}
