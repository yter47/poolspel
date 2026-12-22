namespace PoolSpel.Api.Data.Entities;

public class SystemEntity
{
    public int Id { get; set; }
    public int RoundId { get; set; }
    public RoundEntity Round { get; set; } = null!;
    public string Name { get; set; } = "";
    public int TotalRows { get; set; }
    public decimal CostSek { get; set; }
    public string SelectionsJson { get; set; } = "[]";   // JSONB — List<MatchSelection>
    public string? AnalysisJson { get; set; }            // JSONB — List<MatchAnalysis>, nullable for old records
    public bool IsPlayed { get; set; }                   // sparat system är inte nödvändigtvis spelat
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public SystemResultEntity? SystemResult { get; set; }
}
