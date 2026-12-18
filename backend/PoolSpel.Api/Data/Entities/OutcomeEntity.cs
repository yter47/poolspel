namespace PoolSpel.Api.Data.Entities;

public class OutcomeEntity
{
    public int Id { get; set; }
    public int RoundId { get; set; }
    public RoundEntity Round { get; set; } = null!;
    public string CorrectSignsJson { get; set; } = "[]";          // JSONB — string[]
    public string PrizeDistributionJson { get; set; } = "[]";     // JSONB — PrizeDivision[]
    public DateTime FetchedAt { get; set; } = DateTime.UtcNow;
}
