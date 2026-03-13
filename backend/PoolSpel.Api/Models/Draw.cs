namespace PoolSpel.Api.Models;

/// <summary>
/// Representerar en omgång (draw) i Stryktipset eller Europatipset.
/// </summary>
public record Draw(
    string DrawNumber,
    string Game,
    DateTime CloseTime,
    decimal Jackpot,
    List<Match> Matches
);
