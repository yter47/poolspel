using PoolSpel.Api.Services;

namespace PoolSpel.Backtest;

public sealed record Context(FootballDataService.Db Db, List<FootballDataService.LeagueData> Leagues);

/// <summary>En modell som ger förväntade mål (hemma, borta) för en match.</summary>
public sealed record Predictor(string Name, Func<Context, FootballDataService.LeagueData, FdMatch, (double L, double M)?> Predict);

/// <summary>Modellens sannolikheter för en match.</summary>
public sealed record Prediction(double[] OneXTwo, double[] Over25)
{
    public const double Rho = -0.10;

    public static Prediction From(double lambda, double mu)
    {
        var m = GoalModel.ScoreMatrix(lambda, mu, Rho);
        double over = GoalModel.Prob(m, (h, a) => h + a > 2.5);
        return new Prediction(GoalModel.OneXTwo(m), [over, 1 - over]);
    }
}

public static class Predictors
{
    public const string BaselineName = "Appen nu";

    /// <summary>
    /// Modellerna som jämförs. "Appen nu" är exakt det appen räknar (FootballDataService.Build).
    /// Lägg till en variant här för att pröva en idé, och flytta in den i appen bara om den vinner.
    /// </summary>
    public static IEnumerable<Predictor> All()
    {
        yield return App(BaselineName, useRatings: true);
        yield return App("Gamla lagsnitt (före dec 2026)", useRatings: false);

        var o = FootballDataService.GoalRatings;
        yield return Ratings("Styrkor utan xG", o with { XgShare = 0 }, perLeague: true);
        yield return Ratings("Styrkor bara xG", o with { XgShare = 1 }, perLeague: true);
        yield return Ratings("Styrkor halveringstid 120", o with { HalfLifeDays = 120 }, perLeague: true);
        yield return Ratings("Styrkor halveringstid 270", o with { HalfLifeDays = 270 }, perLeague: true);
        yield return Ratings("Styrkor prior 3", o with { PriorMatches = 3 }, perLeague: true);
        yield return Ratings("Styrkor prior 8", o with { PriorMatches = 8 }, perLeague: true);
        yield return Ratings("Styrkor nya lag svagare", o with { NewTeamAttack = 0.85, NewTeamDefence = 1.15 }, perLeague: true);
        yield return Ratings("Styrkor hela landet (alla divisioner)", o, perLeague: false);
    }

    private static Predictor App(string name, bool useRatings)
    {
        var poisson = new PoissonService(Prediction.Rho);
        return new Predictor(name, (ctx, _, m) =>
        {
            var stats = FootballDataService.Build(ctx.Db, m.Home, m.Away, m.Date, useRatings: useRatings);
            var r = poisson.Calculate(stats?.Strength);
            return r is null ? null : (r.LambdaHome, r.LambdaAway);
        });
    }

    /// <summary>Motståndarjusterade styrkor, anpassade om för varje matchdag (cachas per grupp och dag).</summary>
    private static Predictor Ratings(string name, RatingOptions options, bool perLeague = false)
    {
        var cache = new Dictionary<(object, DateTime), TeamRatings?>();
        return new Predictor(name, (ctx, league, m) =>
        {
            object key = perLeague ? league.Code : league.Group;
            if (!cache.TryGetValue((key, m.Date), out var ratings))
            {
                var source = perLeague
                    ? league.Current.Concat(league.Previous)
                    : ctx.Leagues.Where(l => l.Group == league.Group).SelectMany(l => l.Current.Concat(l.Previous));
                cache[(key, m.Date)] = ratings = TeamRatings.Fit(source, m.Date, options);
            }
            var p = ratings?.Predict(m.Home, m.Away);
            return p is { } x ? (Math.Clamp(x.Lambda, 0.15, 5), Math.Clamp(x.Mu, 0.15, 5)) : null;
        });
    }
}
