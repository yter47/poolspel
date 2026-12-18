namespace PoolSpel.Api.Data.Entities;

public class SystemResultEntity
{
    public int Id { get; set; }
    public int SystemId { get; set; }
    public SystemEntity System { get; set; } = null!;
    public int RoundId { get; set; }
    public int CorrectCount { get; set; }      // best row correct count
    public int BestRowIndex { get; set; }
    public string RowResultsJson { get; set; } = "[]";   // JSONB — RowResult[]
    public DateTime CalculatedAt { get; set; } = DateTime.UtcNow;
}
