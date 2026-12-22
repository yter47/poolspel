namespace PoolSpel.Api.Data.Entities;

/// <summary>
/// Vad som var känt om en omgång vid ett tillfälle före spelstopp. Sparas för framtida backtest,
/// eftersom oddsen försvinner ur Svenska Spels API och fördelningen ändras efter spelstopp.
/// </summary>
public class RoundSnapshotEntity
{
    public int Id { get; set; }
    public int RoundId { get; set; }
    public RoundEntity Round { get; set; } = null!;
    public DateTime FetchedAt { get; set; }         // när svaret hade kommit, alltid före CloseTime
    public DateTime CloseTime { get; set; }         // spelstopp enligt samma svar
    public int MinutesBeforeClose { get; set; }     // hela minuter kvar till spelstopp vid hämtningen
    public string DrawJson { get; set; } = "{}";    // JSONB: omgången som den kom (odds, startOdds, svenskaFolket, currentNetSale, fund …)
}
