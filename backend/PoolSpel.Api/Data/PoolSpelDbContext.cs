using Microsoft.EntityFrameworkCore;
using PoolSpel.Api.Data.Entities;

namespace PoolSpel.Api.Data;

public class PoolSpelDbContext(DbContextOptions<PoolSpelDbContext> options) : DbContext(options)
{
    public DbSet<RoundEntity> Rounds => Set<RoundEntity>();
    public DbSet<SystemEntity> Systems => Set<SystemEntity>();
    public DbSet<OutcomeEntity> Outcomes => Set<OutcomeEntity>();
    public DbSet<SystemResultEntity> SystemResults => Set<SystemResultEntity>();
    public DbSet<RoundSnapshotEntity> RoundSnapshots => Set<RoundSnapshotEntity>();
    public DbSet<OddsetBetEntity> OddsetBets => Set<OddsetBetEntity>();
    public DbSet<OddsetBetLegEntity> OddsetBetLegs => Set<OddsetBetLegEntity>();
    public DbSet<OddsetClosingFetchEntity> OddsetClosingFetches => Set<OddsetClosingFetchEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<RoundEntity>(e =>
        {
            e.ToTable("rounds");
            e.HasKey(r => r.Id);
            e.Property(r => r.DrawNumber).IsRequired();
            e.Property(r => r.GameType).IsRequired();
            e.HasIndex(r => new { r.DrawNumber, r.GameType }).IsUnique();
            e.HasMany(r => r.Systems).WithOne(s => s.Round).HasForeignKey(s => s.RoundId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(r => r.Outcome).WithOne(o => o.Round).HasForeignKey<OutcomeEntity>(o => o.RoundId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SystemEntity>(e =>
        {
            e.ToTable("systems");
            e.HasKey(s => s.Id);
            e.Property(s => s.SelectionsJson).HasColumnType("jsonb");
            e.Property(s => s.AnalysisJson).HasColumnType("jsonb");
            e.HasOne(s => s.SystemResult).WithOne(r => r.System).HasForeignKey<SystemResultEntity>(r => r.SystemId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<OutcomeEntity>(e =>
        {
            e.ToTable("outcomes");
            e.HasKey(o => o.Id);
            e.Property(o => o.CorrectSignsJson).HasColumnType("jsonb");
            e.Property(o => o.PrizeDistributionJson).HasColumnType("jsonb");
        });

        modelBuilder.Entity<SystemResultEntity>(e =>
        {
            e.ToTable("system_results");
            e.HasKey(r => r.Id);
            e.Property(r => r.RowResultsJson).HasColumnType("jsonb");
        });

        modelBuilder.Entity<RoundSnapshotEntity>(e =>
        {
            e.ToTable("round_snapshots", t =>
                t.HasCheckConstraint("CK_round_snapshots_before_close", "\"FetchedAt\" < \"CloseTime\""));
            e.HasKey(s => s.Id);
            e.Property(s => s.DrawJson).HasColumnType("jsonb");
            // Historiken går inte att hämta igen, så den försvinner inte av misstag med omgången
            e.HasOne(s => s.Round).WithMany().HasForeignKey(s => s.RoundId).OnDelete(DeleteBehavior.Restrict);
        });
        // Speldagboken
        modelBuilder.Entity<OddsetBetEntity>(e =>
        {
            e.ToTable("oddset_bets");
            e.HasIndex(b => b.ClientKey).IsUnique();
            e.Property(b => b.StakePerRow).HasPrecision(12, 2);
            e.HasMany(b => b.Legs).WithOne(l => l.Bet).HasForeignKey(l => l.BetId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<OddsetBetLegEntity>(e =>
        {
            e.ToTable("oddset_bet_legs");
            e.Property(l => l.Odds).HasPrecision(10, 3);
        });
        modelBuilder.Entity<OddsetClosingFetchEntity>().ToTable("oddset_closing_fetches");
    }
}
