using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using PoolSpel.Api.Data;
using PoolSpel.Api.Data.Entities;
using PoolSpel.Api.HttpClients;
using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

/// <summary>
/// Spelade kuponger medan matcherna pågår, och sådant som användaren kan ha glömt.
/// Läser bara: rättningen sköts av RoundSettlementService.
/// </summary>
public class LiveService(
    PoolSpelDbContext db, SvenskaSpelClient client, IMemoryCache cache, TimeProvider time, ILogger<LiveService> logger)
{
    /// <summary>Högst ett anrop i minuten per omgång till Svenska Spel, hur många som än tittar.</summary>
    private static readonly TimeSpan FreshFor = TimeSpan.FromSeconds(55);
    private static readonly TimeSpan FinishedFreshFor = TimeSpan.FromHours(1);

    /// <summary>Omgångar äldre än så visas inte, även om någon match aldrig blev spelad.</summary>
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(4);
    /// <summary>En färdig kupong ligger kvar så här länge efter sista avspark.</summary>
    private static readonly TimeSpan KeepFinished = TimeSpan.FromHours(24);

    private static readonly TimeSpan RemindBeforeClose = TimeSpan.FromHours(24);
    private static readonly TimeSpan RemindAfterClose = TimeSpan.FromDays(3);
    /// <summary>Spelet räknas som ett som användaren brukar spela om något system sparats så nyligen.</summary>
    private static readonly TimeSpan ActiveGame = TimeSpan.FromDays(60);
    /// <summary>Så långt efter avspark bör en match vara slut.</summary>
    private static readonly TimeSpan MatchLength = TimeSpan.FromMinutes(135);

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    private sealed record Scores(List<LiveScore> Matches, DateTime? FetchedAt, DateTime TriedAt, bool Stale)
    {
        public bool AllFinished => Matches.Count > 0 && Matches.All(m => m.State == LiveScoreParser.Finished);
    }

    // ---------------------------------------------------------------------------
    // Kupongen live
    // ---------------------------------------------------------------------------

    public async Task<List<LiveCoupon>> GetCouponsAsync()
    {
        var now = Now;
        var oldest = now - MaxAge;
        var systems = await db.Systems.AsNoTracking().Include(s => s.Round)
            .Where(s => s.IsPlayed && s.Round.RoundDate <= now && s.Round.RoundDate > oldest)
            .OrderBy(s => s.Round.RoundDate).ThenBy(s => s.Id)
            .ToListAsync();

        var coupons = new List<LiveCoupon>();
        foreach (var round in systems.GroupBy(s => (s.Round.GameType, s.Round.DrawNumber)))
        {
            var scores = await GetScoresAsync(round.Key.GameType, round.Key.DrawNumber);
            var lastStart = scores.Matches.Max(m => m.Start) ?? round.First().Round.RoundDate!.Value;
            if (scores.AllFinished && now - lastStart > KeepFinished) continue;
            coupons.AddRange(round.Select(s => ToCoupon(s, scores)).OfType<LiveCoupon>());
        }
        return coupons;
    }

    private async Task<Scores> GetScoresAsync(string game, string drawNumber)
    {
        var key = $"live_{game}_{drawNumber}";
        var now = Now;
        var known = cache.Get<Scores>(key);
        if (known is not null && now - known.TriedAt < (known.AllFinished ? FinishedFreshFor : FreshFor)) return known;

        Scores scores;
        try
        {
            var json = await client.GetDrawByNumberJsonAsync(game, drawNumber);
            var matches = json?["draw"] is { } draw ? LiveScoreParser.Parse(draw) : [];
            scores = matches.Count > 0 ? new Scores(matches, now, now, false) : Failed();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            logger.LogWarning(ex, "Kunde inte hämta ställningen i {Game} {DrawNumber}", game, drawNumber);
            scores = Failed();
        }
        return cache.Set(key, scores, MaxAge);

        // Behåll det senaste som gick att hämta, men säg att det kan vara gammalt
        Scores Failed() => new(known?.Matches ?? [], known?.FetchedAt, now, true);
    }

    private static LiveCoupon? ToCoupon(SystemEntity system, Scores scores)
    {
        List<MatchSelection> selections;
        try
        {
            selections = JsonSerializer.Deserialize<List<MatchSelection>>(system.SelectionsJson, JsonOpts) ?? [];
        }
        catch (JsonException)
        {
            return null;
        }
        if (selections.Count == 0) return null;

        var matches = selections.OrderBy(s => s.EventNumber).Select(s =>
        {
            var m = scores.Matches.FirstOrDefault(x => x.EventNumber == s.EventNumber);
            return new LiveCouponMatch(s.EventNumber, s.HomeTeam, s.AwayTeam, m?.Start,
                m?.State ?? LiveScoreParser.Waiting, m?.Status, m?.Home, m?.Away, m?.Sign, s.SelectedOutcomes);
        }).ToList();

        // Systemen är fulla (alla kombinationer), så bästa raden har rätt i varje match där tecknet är med
        int correct = matches.Count(m => m.Sign is not null && m.Selected.Contains(m.Sign));
        int lost = matches.Count(m => m is { State: LiveScoreParser.Finished, Sign: not null } && !m.Selected.Contains(m.Sign));
        return new LiveCoupon(system.Id, system.Name, system.Round.GameType, system.Round.DrawNumber, system.CostSek,
            correct, matches.Count - lost,
            matches.Count(m => m.State != LiveScoreParser.Waiting), matches.Count(m => m.State == LiveScoreParser.Finished),
            scores.FetchedAt, scores.Stale, matches);
    }

    // ---------------------------------------------------------------------------
    // Kvar att göra
    // ---------------------------------------------------------------------------

    public async Task<List<TodoItem>> GetTodoAsync()
    {
        var now = Now;
        var (from, to, active) = (now - RemindAfterClose, now + RemindBeforeClose, now - ActiveGame);

        var rounds = await db.Rounds.AsNoTracking()
            .Where(r => r.RoundDate > from && r.RoundDate <= to && !r.Systems.Any(s => s.IsPlayed))
            .OrderBy(r => r.RoundDate)
            .Select(r => new { r.GameType, r.DrawNumber, r.RoundDate, Saved = r.Systems.Count })
            .ToListAsync();
        var games = await db.Systems.Where(s => s.CreatedAt > active).Select(s => s.Round.GameType).Distinct().ToListAsync();

        var items = new List<TodoItem>();
        foreach (var r in rounds.Where(r => r.RoundDate > now && games.Contains(r.GameType)))
            items.Add(new TodoItem("closing", $"closing-{r.GameType}-{r.DrawNumber}", r.Saved, r.GameType, r.DrawNumber, r.RoundDate));
        foreach (var r in rounds.Where(r => r.RoundDate <= now && r.Saved > 0))
            items.Add(new TodoItem("unmarked", $"unmarked-{r.GameType}-{r.DrawNumber}", r.Saved, r.GameType, r.DrawNumber, r.RoundDate));

        var due = now - MatchLength;
        var bets = await db.OddsetBets.AsNoTracking().Include(b => b.Legs)
            .Where(b => b.Legs.Any(l => l.Result == null && l.Start < due)).ToListAsync();
        // En kupong som redan är förlorad behöver inga fler resultat
        var missing = bets.Where(b => !OddsetDiaryService.IsSettled(b))
            .SelectMany(b => b.Legs).Where(l => l.Result is null && l.Start < due).Select(l => l.Id).Order().ToList();
        // Nyckeln följer det senaste spelet, så ett nytt spel syns även om raden dolts förut
        if (missing.Count > 0) items.Add(new TodoItem("results", $"results-{missing[^1]}", missing.Count));
        return items;
    }
}
