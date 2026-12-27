using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PoolSpel.Api.Data;
using PoolSpel.Api.Data.Entities;
using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

/// <summary>Lägger in ett system som lämnades in hos Svenska Spel men aldrig sparades här.</summary>
public class ManualSystemService(
    PoolSpelDbContext db, IDrawService draws, IOutcomeService outcomes, ILogger<ManualSystemService> logger)
{
    /// <summary>Varje rad rättas och sparas, så antalet måste ha ett tak.</summary>
    public const int MaxRows = 5000;

    private static readonly string[] Signs = ["1", "X", "2"];
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly TimeZoneInfo Sweden = TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm");

    /// <summary>null om omgången inte finns.</summary>
    public async Task<List<RoundMatchDto>?> GetMatchesAsync(int roundId)
    {
        var round = await db.Rounds.AsNoTracking().FirstOrDefaultAsync(r => r.Id == roundId);
        return round is null ? null : await draws.GetRoundMatchesAsync(round.GameType, round.DrawNumber);
    }

    /// <summary>
    /// Sparar systemet som spelat och rättar det om resultatet redan är klart. Finns samma tecken redan
    /// sparade i omgången markeras det systemet som spelat, så att det inte blir en dubblett.
    /// </summary>
    /// <exception cref="ArgumentException">Tecknen går inte att spara. Texten kan visas för användaren.</exception>
    public async Task<int> SaveAsync(ManualSystemRequest request)
    {
        var round = await db.Rounds.FindAsync(request.RoundId) ?? throw new ArgumentException("Omgången finns inte.");
        var matches = await draws.GetRoundMatchesAsync(round.GameType, round.DrawNumber);
        if (matches.Count == 0) throw new ArgumentException("Svenska Spel har inte kvar matcherna i omgången.");

        var chosen = (request.Selections ?? []).ToLookup(s => s.EventNumber, s => s.SelectedOutcomes ?? []);
        var selections = new List<MatchSelection>();
        long rows = 1;
        foreach (var m in matches)
        {
            var given = chosen[m.EventNumber].SelectMany(s => s).ToList();
            if (given.Count == 0) throw new ArgumentException($"Välj tecken i match {m.EventNumber}.");
            if (given.Except(Signs).Any()) throw new ArgumentException($"Ogiltigt tecken i match {m.EventNumber}.");
            var signs = Signs.Where(given.Contains).ToList();
            rows *= signs.Count;
            // Chans och värde var aldrig uträknade för det här systemet, därför 0
            selections.Add(new MatchSelection(m.EventNumber, m.HomeTeam, m.AwayTeam, signs, signs.Count > 1, false, 0, 0));
        }
        if (rows > MaxRows) throw new ArgumentException($"Högst {MaxRows} rader går att spara.");

        var saved = await db.Systems.Where(s => s.RoundId == round.Id).ToListAsync();
        var system = saved.FirstOrDefault(s => Key(Read(s.SelectionsJson)) == Key(selections));
        if (system is null)
        {
            system = new SystemEntity
            {
                RoundId = round.Id, Name = NameFor(round), TotalRows = (int)rows, CostSek = rows,
                SelectionsJson = JsonSerializer.Serialize(selections, JsonOpts), CreatedAt = DateTime.UtcNow,
            };
            db.Systems.Add(system);
        }
        system.IsPlayed = true;
        await db.SaveChangesAsync();
        logger.LogInformation("Lade in system {SystemId} i efterhand för omgång {DrawNumber}", system.Id, round.DrawNumber);

        await outcomes.SettleSystemAsync(system.Id);
        return system.Id;
    }

    /// <summary>"ET 27/12", dagen då spelet stängde i svensk tid.</summary>
    private static string NameFor(RoundEntity round)
    {
        var game = round.GameType == "stryktipset" ? "ST" : "ET";
        return round.RoundDate is { } close
            ? $"{game} {TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(close, DateTimeKind.Utc), Sweden).ToString("d'/'M", CultureInfo.InvariantCulture)}"
            : $"{game} {round.DrawNumber}";
    }

    private static string Key(IEnumerable<MatchSelection> selections) => string.Join(' ',
        selections.OrderBy(s => s.EventNumber).Select(s => $"{s.EventNumber}:{string.Concat(s.SelectedOutcomes.Order(StringComparer.Ordinal))}"));

    private static List<MatchSelection> Read(string json)
    {
        try { return JsonSerializer.Deserialize<List<MatchSelection>>(json, JsonOpts) ?? []; }
        catch (JsonException) { return []; }
    }
}
