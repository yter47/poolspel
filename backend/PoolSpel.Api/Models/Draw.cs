namespace PoolSpel.Api.Models;

/// <summary>
/// Representerar en omgång (draw) i Stryktipset eller Europatipset.
/// </summary>
/// <param name="Jackpot">Visningsbelopp: jackpot om den finns, annars omsättning (bakåtkompatibelt).</param>
/// <param name="Turnover">Aktuell nettoomsättning i kronor ("currentNetSale"). Växer fram till spelstopp.</param>
/// <param name="JackpotAmount">Extra pengar i 13-rättspotten (0 om ingen jackpot).</param>
/// <param name="RowPrice">Pris per rad i kronor.</param>
public record Draw(
    string DrawNumber,
    string Game,
    DateTime CloseTime,
    decimal Jackpot,
    List<Match> Matches,
    decimal Turnover = 0m,
    decimal JackpotAmount = 0m,
    decimal RowPrice = 1m
);
