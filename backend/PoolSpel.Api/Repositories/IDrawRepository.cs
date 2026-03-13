using PoolSpel.Api.Models;

namespace PoolSpel.Api.Repositories;

/// <summary>
/// Repository-interface för persistering av omgångar.
/// Implementeras när PostgreSQL läggs till i projektet.
///
/// Registrera implementationen i Program.cs:
///   builder.Services.AddScoped&lt;IDrawRepository, DrawRepository&gt;();
/// </summary>
public interface IDrawRepository
{
    Task<Draw?> GetDrawAsync(string game, string drawNumber);
    Task<List<Draw>> GetDrawsAsync(string game);
    Task SaveDrawAsync(Draw draw);
}
