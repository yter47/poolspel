namespace PoolSpel.Api.Data.Entities;

public class RoundEntity
{
    public int Id { get; set; }
    public string DrawNumber { get; set; } = "";
    public string GameType { get; set; } = "";      // stryktipset | europatipset
    public DateTime? RoundDate { get; set; }        // close time from SS API
    public string Status { get; set; } = "open";    // open | closed
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    // Automatisk rättning
    public int SettlementAttempts { get; set; }
    public DateTime? LastSettlementAttemptAt { get; set; }

    public List<SystemEntity> Systems { get; set; } = [];
    public OutcomeEntity? Outcome { get; set; }
}
