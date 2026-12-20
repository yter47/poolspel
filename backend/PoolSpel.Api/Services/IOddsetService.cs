using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

public interface IOddsetService
{
    /// <summary>Fotbollsligor med kommande matcher, populära först. Cachas i 30 minuter.</summary>
    Task<List<OddsetLeague>> GetLeaguesAsync();

    /// <summary>Kommande matcher i en liga med 1X2-odds. Cachas i 2 minuter.</summary>
    Task<List<OddsetEvent>> GetEventsAsync(string path);

    /// <summary>
    /// Räknar fram spelbara utfall med vår sannolikhet och förväntat värde för varje match,
    /// och låter Claude (eller modellen) välja ett spel per match.
    /// </summary>
    /// <param name="betTypes">Speltyper att välja bland (se OddsetService.BetTypes). Tomt = alla.</param>
    /// <param name="useClaude">false = modellen väljer, utan Claude-anrop.</param>
    Task<List<OddsetMatchAnalysis>> AnalyzeAsync(
        IReadOnlyList<long> eventIds, bool includeStats, IReadOnlyCollection<string>? betTypes = null,
        bool useClaude = true);

    /// <summary>Hur Claude-steget gick i senaste analysen ("ok", "off", "no-credits", "auth", "refused", "error").</summary>
    string ClaudeStatus { get; }

    /// <summary>Skarpa odds: om nyckel finns och hur många anrop som är kvar denna månad.</summary>
    SharpStatus SharpStatus { get; }
}
