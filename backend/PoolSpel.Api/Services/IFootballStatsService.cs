using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

public interface IFootballStatsService
{
    /// <summary>
    /// Hämtar statistik från API-Football för en match.
    /// Resultatet cachas i 60 minuter.
    /// </summary>
    Task<MatchStats?> GetMatchStatsAsync(string homeTeam, string awayTeam, DateTime matchDate);
}
