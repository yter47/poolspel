using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;
using PoolSpel.Api.HttpClients;
using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

/// <summary>
/// Oddset: välj matcher, få ett spel per match.
///
/// För varje match:
///   1. Marknad – varje Oddset-marknad får sin marginal borttagen (potensmetoden).
///      Förväntade mål (λ, μ) anpassas dessutom till oddsets 1X2 och över/under 2,5.
///   2. Modell  – Dixon-Coles på statistik från API-Football (samma som för tipset).
///   3. Blandning – logaritmisk pool per marknad med samma vikter som tipsanalysen.
///      Hörnor, kort och skott på mål: Poisson på lagens säsongssnitt (football-data.co.uk),
///      blandat med marknaden med en lägre modellvikt (Oddset:CountModelWeight).
///      Målskyttar: Oddsets andelar mellan spelarna behålls, men skalas till lagets
///      förväntade mål enligt blandningen (vi har ingen egen spelardata).
///   4. Val – Claude väljer ett spel per match ur kandidaterna, med motivering.
///      Utan Claude väljs utfallet med högst förväntat värde bland rimliga chanser.
///
/// Oddset är grunden för bedömningen. Odds från fler bolag (BookmakerOddsService) läggs till per spel.
/// Appen lägger inga spel – kupongen byggs här och spelas hos spelbolaget.
/// </summary>
public partial class OddsetService : IOddsetService
{
    // Kambis kriterie-id:n (samma för alla matcher)
    private const long FullTime = 1001159858;
    private const long DoubleChance = 1001159922;
    private const long DrawNoBet = 1001159666;
    private const long TotalGoals = 1001159926;
    private const long BothTeamsScore = 1001642858;
    private const long Handicap3Way = 1001224081;
    private const long AnytimeScorer = 1001159886;
    private const long TotalCorners = 1001159897;
    private const long MostCorners = 1001159807;
    private const long TotalCards = 1001159529;
    private const long MostCards = 1002506037;
    private const long TotalShotsOnTarget = 1002035667;
    private const long MostShotsOnTarget = 1002035664;

    public const int MaxEvents = 8;

    /// <summary>Högst så många matcher i en värdesökning (varje match är ett anrop till Oddset).</summary>
    public const int MaxScanEvents = 60;
    public const int MaxScanLeagues = 12;
    private static readonly SemaphoreSlim EventThrottle = new(6, 6);

    /// <summary>Antal ligor (populära först) vars matcher räknas när ligalistan byggs.</summary>
    private const int LeaguesToCheck = 30;


    private const double MinOdds = 1.15;
    private const double MaxOdds = 15;
    private const double MinPickProbability = 0.30;
    private const double MinScorerProbability = 0.20;
    private const int CandidatesPerType = 10;
    private const int PromptSelectionsPerType = 6;
    private const int ScorersPerMatch = 12;

    private static readonly TimeSpan LeagueCache = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan EventCache = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ClaudeCache = TimeSpan.FromMinutes(30);
    private static readonly CultureInfo Sv = CultureInfo.GetCultureInfo("sv-SE");

    private readonly OddsetClient _client;
    private readonly SharpOddsService _sharp;
    private readonly BookmakerOddsService _bookmakers;
    private readonly IFootballStatsService _stats;
    private readonly IPoissonService _poisson;
    private readonly ClaudeClient _claude;
    private readonly IMemoryCache _cache;
    private readonly ILogger<OddsetService> _logger;

    private readonly double _wMarket;
    private readonly double _wModel;
    private readonly double _rho;
    private readonly double _maxClaudePp;
    private readonly bool _useClaude;
    private readonly double _scorerMargin;
    private readonly double _wCount;
    private readonly double _oneSidedMargin;

    public OddsetService(
        OddsetClient client, IFootballStatsService stats, IPoissonService poisson, ClaudeClient claude,
        IMemoryCache cache, IConfiguration configuration, ILogger<OddsetService> logger, SharpOddsService sharp,
        BookmakerOddsService bookmakers)
    {
        _bookmakers = bookmakers;
        _sharp = sharp;
        _client = client;
        _stats = stats;
        _poisson = poisson;
        _claude = claude;
        _cache = cache;
        _logger = logger;

        double wm = configuration.GetValue("Model:MarketWeight", 1.0);
        double wp = configuration.GetValue("Model:PoissonWeight", 0.0);
        if (wm + wp <= 0) wm = 1;
        _wMarket = wm / (wm + wp);
        _wModel = wp / (wm + wp);
        _rho = configuration.GetValue("Model:DixonColesRho", -0.10);
        _maxClaudePp = configuration.GetValue("Oddset:MaxClaudeAdjustmentPp", 10.0);
        _useClaude = configuration.GetValue("Model:UseClaude", true);
        _scorerMargin = configuration.GetValue("Oddset:ScorerMargin", 0.20);
        _wCount = Math.Clamp(configuration.GetValue("Oddset:CountModelWeight", 0.15), 0, 1);
        _oneSidedMargin = configuration.GetValue("Oddset:OneSidedMargin", 0.08);
    }

    public string ClaudeStatus { get; private set; } = "off";

    public SharpStatus SharpStatus => _sharp.Status;

    // ---------------------------------------------------------------------------
    // Ligor och matcher
    // ---------------------------------------------------------------------------

    public async Task<List<OddsetLeague>> GetLeaguesAsync()
    {
        if (_cache.TryGetValue("oddset_leagues", out List<OddsetLeague>? cached) && cached is not null)
            return cached;

        var root = await _client.GetGroupTreeAsync();
        var football = root?["group"]?["groups"]?.AsArray()
            .FirstOrDefault(g => g?["termKey"]?.GetValue<string>() == "football");

        var leagues = new List<(OddsetLeague League, long Sort)>();
        foreach (var country in football?["groups"]?.AsArray() ?? [])
        {
            if (country is null) continue;
            var cKey = country["termKey"]?.GetValue<string>() ?? "";
            if (cKey.StartsWith("esports", StringComparison.Ordinal)) continue;

            var cName = country["name"]?.GetValue<string>() ?? cKey;
            long? cSort = Num(country["sortOrder"]);
            var subs = country["groups"]?.AsArray();

            if (subs is null || subs.Count == 0)
            {
                int count = country["eventCount"]?.GetValue<int>() ?? 0;
                if (count > 0)
                    leagues.Add((new OddsetLeague(cKey, cName, "", count, cSort is not null), cSort ?? long.MaxValue));
                continue;
            }

            foreach (var league in subs)
            {
                if (league is null) continue;
                int count = league["eventCount"]?.GetValue<int>() ?? 0;
                if (count == 0) continue;
                var lKey = league["termKey"]?.GetValue<string>() ?? "";
                long? lSort = Num(league["sortOrder"]);
                leagues.Add((new OddsetLeague($"{cKey}/{lKey}", league["name"]?.GetValue<string>() ?? lKey, cName, count,
                    cSort is not null && lSort is not null),
                    cSort is { } cs ? cs * 1000 + (lSort ?? 999) : long.MaxValue));
            }
        }

        var ordered = leagues
            .OrderByDescending(l => l.League.Popular)
            .ThenBy(l => l.Sort)
            .ThenByDescending(l => l.League.EventCount)
            .Select(l => l.League)
            .ToList();

        // Gruppens eventCount räknar även långtidsspel (t.ex. "Vinnare av Champions League"),
        // så en liga kan se aktiv ut utan en enda match. Räkna matcherna i de största ligorna.
        using var throttle = new SemaphoreSlim(6);
        var checkedCounts = await Task.WhenAll(ordered.Take(LeaguesToCheck).Select(async l =>
        {
            await throttle.WaitAsync();
            try { return l with { MatchCount = (await GetEventsAsync(l.Path)).Count }; }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Kunde inte räkna matcher i {Path}", l.Path);
                return l;
            }
            finally { throttle.Release(); }
        }));

        // Ligor med matcher först (i Oddsets ordning), sedan okontrollerade, sist de utan matcher
        var result = checkedCounts.Concat(ordered.Skip(LeaguesToCheck))
            .Select(l => l with { Sharp = SharpOddsService.SportKeys.ContainsKey(l.Path) })
            .Select((l, i) => (League: l, Index: i))
            .OrderBy(x => x.League.MatchCount switch { > 0 => 0, null => 1, _ => 2 })
            .ThenBy(x => x.Index)
            .Select(x => x.League)
            .ToList();

        _cache.Set("oddset_leagues", result, LeagueCache);
        return result;
    }

    /// <summary>Kambi skickar sortOrder ibland som sträng, ibland som tal.</summary>
    private static long? Num(JsonNode? node) => node is JsonValue v
        ? v.TryGetValue<long>(out var l) ? l
          : v.TryGetValue<string>(out var str) && long.TryParse(str, out var parsed) ? parsed : null
        : null;

    [GeneratedRegex("^[a-z0-9_\\-]+(/[a-z0-9_\\-]+)?$")]
    private static partial Regex PathPattern();

    public static bool IsValidPath(string path) => PathPattern().IsMatch(path);

    public async Task<List<OddsetEvent>> GetEventsAsync(string path)
    {
        if (!IsValidPath(path)) throw new ArgumentException("Ogiltig liga.", nameof(path));

        var key = $"oddset_events_{path}";
        if (_cache.TryGetValue(key, out List<OddsetEvent>? cached) && cached is not null)
            return cached;

        var root = await _client.GetLeagueEventsAsync(path);
        var result = new List<OddsetEvent>();
        foreach (var item in root?["events"]?.AsArray() ?? [])
        {
            var ev = item?["event"];
            if (ev is null || ev["state"]?.GetValue<string>() != "NOT_STARTED") continue;
            var home = ev["homeName"]?.GetValue<string>()?.Trim();
            var away = ev["awayName"]?.GetValue<string>()?.Trim();
            if (string.IsNullOrEmpty(home) || string.IsNullOrEmpty(away)) continue;

            var offer = item?["betOffers"]?.AsArray()
                .FirstOrDefault(b => b?["criterion"]?["id"]?.GetValue<long>() == FullTime);
            decimal? Odds(string type) => offer?["outcomes"]?.AsArray()
                .FirstOrDefault(o => o?["type"]?.GetValue<string>() == type)?["odds"]?.GetValue<int>() is int o
                ? o / 1000m : null;

            result.Add(new OddsetEvent(
                ev["id"]!.GetValue<long>(), home, away,
                ev["start"]!.GetValue<DateTime>().ToUniversalTime(),
                ev["group"]?.GetValue<string>() ?? "",
                Odds("OT_ONE"), Odds("OT_CROSS"), Odds("OT_TWO")));
        }

        result = result.OrderBy(e => e.Start).ToList();
        _cache.Set(key, result, EventCache);
        return result;
    }

    // ---------------------------------------------------------------------------
    // Analys
    // ---------------------------------------------------------------------------

    private record Outcome(long Id, string Label, string Type, double Odds, int? Line, string? Participant, long? TeamId);
    private record Offer(long Id, long CriterionId, string Label, List<Outcome> Outcomes);
    private record EventInfo(long Id, string Home, string Away, DateTime Start, string League, long? HomeTeamId,
        string Path = "", string? EnglishHome = null, string? EnglishAway = null);

    private record Prepared(
        EventInfo Event, MatchStats? Stats, PoissonResult? Model, SharpPrices? Sharp,
        double LambdaHome, double LambdaAway,
        List<OddsetSelection> Candidates, List<OddsetSelection> Scorers);

    /// <summary>Speltyper som användaren kan begränsa valet till.</summary>
    public static readonly string[] BetTypes = ["result", "goals", "player", "corners", "cards", "shots"];

    /// <summary>"Pengarna tillbaka vid oavgjort" räknas som resultatspel.</summary>
    private static string BetType(OddsetSelection s) => s.Kind == "dnb" ? "result" : s.Kind;

    public Task<List<OddsetMatchAnalysis>> AnalyzeAsync(
        IReadOnlyList<long> eventIds, bool includeStats, IReadOnlyCollection<string>? betTypes = null,
        bool useClaude = true, string? bookmaker = null)
    {
        var allowed = betTypes?.Where(t => BetTypes.Contains(t)).ToHashSet() ?? [];
        if (allowed.Count == 0) allowed = [.. BetTypes];
        return AnalyzeCoreAsync(eventIds.Distinct().Take(MaxEvents).ToList(), includeStats, allowed, useClaude, bookmaker);
    }

    public async Task<OddsetScanResult> ScanAsync(IReadOnlyList<string> paths, DateTime from, DateTime to)
    {
        var valid = paths.Where(IsValidPath).Distinct().Take(MaxScanLeagues).ToList();
        var now = DateTime.UtcNow;
        if (from < now) from = now;

        var lists = await Task.WhenAll(valid.Select(async p =>
        {
            try { return await GetEventsAsync(p); }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Kunde inte hämta matcher i {Path}", p);
                return [];
            }
        }));
        var inPeriod = lists.SelectMany(l => l)
            .Where(e => e.Start >= from && e.Start <= to)
            .DistinctBy(e => e.Id)
            .OrderBy(e => e.Start)
            .ToList();
        var ids = inPeriod.Take(MaxScanEvents).Select(e => e.Id).ToList();

        var analyses = await AnalyzeCoreAsync(ids, includeStats: true, [.. BetTypes], useClaude: false);
        return new OddsetScanResult(analyses, inPeriod.Count, ids.Count, _sharp.Status.Remaining);
    }

    private async Task<List<OddsetMatchAnalysis>> AnalyzeCoreAsync(
        List<long> ids, bool includeStats, HashSet<string> allowed, bool useClaude, string? bookmaker = null)
    {
        var pricesTask = _bookmakers.GetAsync(ids);
        var loaded = await Task.WhenAll(ids.Select(async id =>
        {
            await EventThrottle.WaitAsync();
            try { return await LoadEventAsync(id); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                _logger.LogWarning("Match {Id} gick inte att hämta från Oddset: {Message}", id, ex.Message);
                return null;
            }
            finally { EventThrottle.Release(); }
        }));
        var events = loaded.Where(e => e is not null).Select(e => e!.Value).ToList();

        var statsList = await Task.WhenAll(events.Select(async e =>
        {
            if (!includeStats) return null;
            try { return await _stats.GetMatchStatsAsync(e.Info.Home, e.Info.Away, e.Info.Start); }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Statistik saknas för {Home} – {Away}", e.Info.Home, e.Info.Away);
                return null;
            }
        }));

        // Skarpa odds hämtas en gång per liga (cachas), så sekventiellt kostar inga extra anrop
        var sharpList = new List<(SharpPrices? Prices, string? Note)>();
        foreach (var e in events)
        {
            SharpPrices? prices = null;
            try
            {
                prices = await _sharp.GetAsync(e.Info.Path, e.Info.EnglishHome ?? e.Info.Home,
                    e.Info.EnglishAway ?? e.Info.Away, e.Info.Start);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Skarpa odds saknas för {Home} – {Away}", e.Info.Home, e.Info.Away);
            }
            sharpList.Add((prices, prices is null ? _sharp.Status.Message : null));
        }

        var bookmakerOdds = await pricesTask;
        var prepared = events.Select((e, i) =>
            Prepare(e.Info, e.Offers, statsList[i], sharpList[i].Prices, bookmakerOdds.Prices.GetValueOrDefault(e.Info.Id))).ToList();
        Dictionary<long, ClaudePick> claudePicks = [];
        if (useClaude) claudePicks = await GetClaudePicksAsync(prepared, allowed, bookmaker);
        else ClaudeStatus = "off";

        return prepared.Select(p => new OddsetMatchAnalysis(
            p.Event.Id, p.Event.Home, p.Event.Away, p.Event.Start, p.Event.League,
            Math.Round(p.LambdaHome, 2), Math.Round(p.LambdaAway, 2),
            p.Model?.LambdaHome, p.Model?.LambdaAway,
            p.Stats?.Strength?.DataSource,
            p.Candidates, p.Scorers,
            FinalPick(p, claudePicks.GetValueOrDefault(p.Event.Id), allowed, bookmaker),
            p.Sharp?.Source, p.Sharp?.UpdatedAt,
            _sharp.Status.Configured ? sharpList[prepared.IndexOf(p)].Note : null,
            p.Event.Path, p.Event.EnglishHome, p.Event.EnglishAway,
            MissingBookmakers: BookmakerOddsService.Operators.Keys
                .Where(b => bookmakerOdds.Prices.GetValueOrDefault(p.Event.Id)?.ContainsKey(b) != true
                            && !bookmakerOdds.Failed.Contains((b, p.Event.Id))).ToList(),
            FailedBookmakers: BookmakerOddsService.Operators.Keys
                .Where(b => bookmakerOdds.Failed.Contains((b, p.Event.Id))).ToList())).ToList();
    }

    private async Task<(EventInfo Info, List<Offer> Offers)?> LoadEventAsync(long id)
    {
        var key = $"oddset_offers_{id}";
        if (!_cache.TryGetValue(key, out (EventInfo, List<Offer>)? data) || data is null)
        {
            var root = await _client.GetEventOffersAsync(id);
            var ev = root?["events"]?.AsArray().FirstOrDefault();
            if (ev is null) return null;

            var home = ev["homeName"]?.GetValue<string>()?.Trim() ?? "";
            var away = ev["awayName"]?.GetValue<string>()?.Trim() ?? "";
            long? homeTeamId = ev["participants"]?.AsArray()
                .FirstOrDefault(p => p?["home"]?.GetValue<bool>() == true)?["participantId"]?.GetValue<long>();
            // Sökvägen (t.ex. england/premier_league) och engelska lagnamn används för de skarpa oddsen
            var path = string.Join('/', (ev["path"]?.AsArray() ?? [])
                .Select(p => p?["termKey"]?.GetValue<string>()).Where(k => k is not null && k != "football"));
            var english = ev["englishName"]?.GetValue<string>()?.Split(" - ", 2);
            var info = new EventInfo(id, home, away, ev["start"]!.GetValue<DateTime>().ToUniversalTime(),
                ev["group"]?.GetValue<string>() ?? "", homeTeamId, path,
                english?.Length == 2 ? english[0].Trim() : null, english?.Length == 2 ? english[1].Trim() : null);

            var offers = new List<Offer>();
            foreach (var b in root?["betOffers"]?.AsArray() ?? [])
            {
                if (b is null || b["suspended"]?.GetValue<bool>() == true) continue;
                var outcomes = new List<Outcome>();
                foreach (var o in b["outcomes"]?.AsArray() ?? [])
                {
                    if (o?["odds"] is null || o["status"]?.GetValue<string>() is { } s && s != "OPEN") continue;
                    outcomes.Add(new Outcome(
                        o["id"]!.GetValue<long>(),
                        o["label"]?.GetValue<string>() ?? "",
                        o["type"]?.GetValue<string>() ?? "",
                        o["odds"]!.GetValue<int>() / 1000.0,
                        o["line"]?.GetValue<int>(),
                        o["participant"]?.GetValue<string>()?.Trim(),
                        o["eventParticipantId"]?.GetValue<long>()));
                }
                if (outcomes.Count == 0) continue;
                offers.Add(new Offer(b["id"]!.GetValue<long>(), b["criterion"]?["id"]?.GetValue<long>() ?? 0,
                    b["criterion"]?["label"]?.GetValue<string>()?.Trim() ?? "", outcomes));
            }

            data = (info, offers);
            _cache.Set(key, data, EventCache);
        }

        if (data.Value.Item1.Start <= DateTime.UtcNow) return null; // redan startad
        return data;
    }

    private Prepared Prepare(EventInfo ev, List<Offer> offers, MatchStats? stats, SharpPrices? sharp = null,
        Dictionary<string, Dictionary<long, BookmakerOutcome>>? bookmakers = null)
    {
        var model = _poisson.Calculate(stats?.Strength);
        var modelMatrix = model is null ? null : GoalModel.ScoreMatrix(model.LambdaHome, model.LambdaAway, _rho);
        var selections = new List<OddsetSelection>();

        var fullTime = offers.FirstOrDefault(o => o.CriterionId == FullTime && o.Outcomes.Count == 3);
        var o1 = fullTime?.Outcomes.FirstOrDefault(x => x.Type == "OT_ONE");
        var oX = fullTime?.Outcomes.FirstOrDefault(x => x.Type == "OT_CROSS");
        var o2 = fullTime?.Outcomes.FirstOrDefault(x => x.Type == "OT_TWO");
        if (o1 is null || oX is null || o2 is null)
            return new Prepared(ev, stats, model, sharp, 0, 0, [], []);

        // Steg 1: marknadens λ ur 1X2 och över/under 2,5
        var m1x2 = GoalModel.Devig([o1.Odds, oX.Odds, o2.Odds]);
        double? over25 = null;
        var ou25 = offers.FirstOrDefault(o => o.CriterionId == TotalGoals && o.Outcomes.Count == 2 && o.Outcomes.All(x => x.Line == 2500));
        if (ou25 is not null)
        {
            var over = ou25.Outcomes.FindIndex(x => x.Type == "OT_OVER");
            if (over >= 0) over25 = GoalModel.Devig(ou25.Outcomes.Select(x => x.Odds).ToList())[over];
        }
        var (lm, um) = GoalModel.FitToMarket(m1x2, over25, _rho);
        double lb = model is null ? lm : Math.Exp(_wMarket * Math.Log(lm) + _wModel * Math.Log(model.LambdaHome));
        double ub = model is null ? um : Math.Exp(_wMarket * Math.Log(um) + _wModel * Math.Log(model.LambdaAway));

        double[] Blend(double[] market, double[]? modelP) =>
            modelP is null ? market : GoalModel.LogPool(market, _wMarket, modelP, _wModel);

        double[]? ModelProbs(IEnumerable<Func<int, int, bool>> preds)
        {
            if (modelMatrix is null) return null;
            var p = preds.Select(f => GoalModel.Prob(modelMatrix, f)).ToArray();
            double t = p.Sum();
            return p.Select(x => x / t).ToArray();
        }

        void AddGroup(Offer offer, string market, string kind,
            IReadOnlyList<(Outcome O, string Label, Func<int, int, bool> Pred)> items, string[]? sharpKeys = null)
        {
            var mk = GoalModel.Devig(items.Select(x => x.O.Odds).ToList());
            var md = ModelProbs(items.Select(x => x.Pred));
            var p = Blend(mk, md);
            for (int i = 0; i < items.Count; i++)
                selections.Add(Selection(offer, items[i].O, market, items[i].Label, kind, mk[i], md?[i], p[i],
                    sharpKey: sharpKeys?[i]));
        }

        // 1X2. Finns skarpa odds (Betfair-börsen/Pinnacle) är de vår bedömning – de har visat sig
        // stämma med utfallen, vilket varken Oddset eller vår modell gör lika bra.
        Func<int, int, bool> home = (h, a) => h > a, draw = (h, a) => h == a, away = (h, a) => h < a;
        var md1x2 = ModelProbs([home, draw, away]);
        var s1x2 = sharp?.OneXTwo;
        var b1x2 = s1x2 ?? Blend(m1x2, md1x2);
        for (int i = 0; i < 3; i++)
        {
            var o = new[] { o1, oX, o2 }[i];
            var label = new[] { $"1 – {ev.Home}", "X – Oavgjort", $"2 – {ev.Away}" }[i];
            selections.Add(Selection(fullTime!, o, "Fulltid", label, "result", m1x2[i], md1x2?[i], b1x2[i], s1x2?[i],
                new[] { "1x2:1", "1x2:X", "1x2:2" }[i]));
        }

        // Dubbelchans (överlappande utfall – räknas ur 1X2)
        if (offers.FirstOrDefault(o => o.CriterionId == DoubleChance) is { } dc)
        {
            foreach (var o in dc.Outcomes)
            {
                int[]? idx = o.Label switch { "1X" => [0, 1], "12" => [0, 2], "X2" => [1, 2], _ => null };
                if (idx is null) continue;
                var label = o.Label switch
                {
                    "1X" => $"1X – {ev.Home} eller oavgjort",
                    "12" => "12 – inte oavgjort",
                    _ => $"X2 – {ev.Away} eller oavgjort",
                };
                selections.Add(Selection(dc, o, "Dubbelchans", label, "result",
                    idx.Sum(i => m1x2[i]), md1x2 is null ? null : idx.Sum(i => md1x2[i]), idx.Sum(i => b1x2[i]),
                    s1x2 is null ? null : idx.Sum(i => s1x2[i]), $"dc:{o.Label}"));
            }
        }

        // Pengarna tillbaka vid oavgjort: oavgjort ger insatsen tillbaka
        if (offers.FirstOrDefault(o => o.CriterionId == DrawNoBet) is { } dnb)
        {
            foreach (var o in dnb.Outcomes)
            {
                int win = o.Type == "OT_ONE" ? 0 : o.Type == "OT_TWO" ? 2 : -1;
                if (win < 0) continue;
                double ev2 = b1x2[win] * o.Odds + b1x2[1] - 1;
                selections.Add(new OddsetSelection(
                    $"{dnb.Id}:{o.Id}", "Pengarna tillbaka vid oavgjort", win == 0 ? ev.Home : ev.Away, "dnb",
                    (decimal)o.Odds,
                    R(m1x2[win] + m1x2[1]), md1x2 is null ? null : R(md1x2[win] + md1x2[1]),
                    R(b1x2[win] + b1x2[1]), Math.Round(ev2, 4),
                    s1x2 is null ? null : R(s1x2[win] + s1x2[1]), win == 0 ? "dnb:1" : "dnb:2"));
            }
        }

        // Antal mål (halva linjer), båda lagen gör mål, lagens mål, 3-vägshandikapp
        foreach (var offer in offers)
        {
            if (offer.CriterionId == TotalGoals && TwoWayLine(offer) is { } t && t.Line is >= 0.5 and <= 5.5)
            {
                double l = t.Line;
                if (sharp?.OverByLine.TryGetValue(l, out var sOver) == true)
                {
                    var mk = GoalModel.Devig([t.Over.Odds, t.Under.Odds]);
                    var md = ModelProbs([(h, a) => h + a > l, (h, a) => h + a < l]);
                    selections.Add(Selection(offer, t.Over, "Antal mål", $"Över {Fmt(l)} mål", "goals", mk[0], md?[0], sOver, sOver,
                        SharpSelection.OverUnder(true, l)));
                    selections.Add(Selection(offer, t.Under, "Antal mål", $"Under {Fmt(l)} mål", "goals", mk[1], md?[1], 1 - sOver, 1 - sOver,
                        SharpSelection.OverUnder(false, l)));
                    continue;
                }
                AddGroup(offer, "Antal mål", "goals",
                [
                    (t.Over, $"Över {Fmt(l)} mål", (h, a) => h + a > l),
                    (t.Under, $"Under {Fmt(l)} mål", (h, a) => h + a < l),
                ], [SharpSelection.OverUnder(true, l), SharpSelection.OverUnder(false, l)]);
            }
            else if (offer.CriterionId == BothTeamsScore && offer.Outcomes.Count == 2)
            {
                var yes = offer.Outcomes.FirstOrDefault(x => x.Type == "OT_YES");
                var no = offer.Outcomes.FirstOrDefault(x => x.Type == "OT_NO");
                if (yes is null || no is null) continue;
                AddGroup(offer, "Båda lagen gör mål", "goals",
                [
                    (yes, "Ja – båda lagen gör mål", (h, a) => h > 0 && a > 0),
                    (no, "Nej – minst ett lag håller nollan", (h, a) => h == 0 || a == 0),
                ]);
            }
            else if (offer.Label.StartsWith("Antal mål för ", StringComparison.Ordinal) && TwoWayLine(offer) is { } tt
                     && tt.Line is >= 0.5 and <= 3.5)
            {
                var team = offer.Label["Antal mål för ".Length..].Trim();
                bool isHome = team == ev.Home;
                if (!isHome && team != ev.Away) continue; // halvlekar m.m.
                double l = tt.Line;
                AddGroup(offer, $"Antal mål för {team}", "goals",
                [
                    (tt.Over, $"{team} över {Fmt(l)} mål", isHome ? (Func<int, int, bool>)((h, a) => h > l) : (h, a) => a > l),
                    (tt.Under, $"{team} under {Fmt(l)} mål", isHome ? (Func<int, int, bool>)((h, a) => h < l) : (h, a) => a < l),
                ]);
            }
            else if (offer.CriterionId == Handicap3Way && offer.Outcomes.Count == 3
                     && offer.Outcomes[0].Line is int line && line % 1000 == 0 && Math.Abs(line) <= 3000 && line != 0)
            {
                var h1 = offer.Outcomes.FirstOrDefault(x => x.Type == "OT_ONE");
                var hx = offer.Outcomes.FirstOrDefault(x => x.Type == "OT_CROSS");
                var h2 = offer.Outcomes.FirstOrDefault(x => x.Type == "OT_TWO");
                if (h1 is null || hx is null || h2 is null) continue;
                int hcp = line / 1000;
                var market = $"Handikapp {ev.Home} {hcp:+0;−0}";
                AddGroup(offer, market, "goals",
                [
                    (h1, $"1 – {ev.Home} vinner med {hcp:+0;−0}", (h, a) => h - a + hcp > 0),
                    (hx, $"X – oavgjort med {hcp:+0;−0}", (h, a) => h - a + hcp == 0),
                    (h2, $"2 – {ev.Away} med {-hcp:+0;−0}", (h, a) => h - a + hcp < 0),
                ]);
            }
        }

        AddCountSelections(ev, offers, stats?.Counts, selections);

        // Källans rättvisa odds, källa och tid per spel (sparas i dagboken)
        if (sharp is not null)
            selections = selections.Select(s => SharpSelection.Fair(sharp, s.SharpKey) is { } f
                ? s with { SharpFairOdds = Math.Round(f.Odds, 4), SharpSource = f.Source, SharpUpdated = f.UpdatedAt }
                : s).ToList();
        selections = WithPrices(selections, offers, bookmakers);

        // Bästa värdena per speltyp, så att varje typ har alternativ även när en annan dominerar
        var candidates = selections
            .Where(s => (double)s.Odds >= MinOdds && (double)s.Odds <= MaxOdds)
            .GroupBy(BetType)
            .SelectMany(g => g.OrderByDescending(BookmakerOddsService.BestEv).Take(CandidatesPerType))
            .OrderByDescending(BookmakerOddsService.BestEv)
            .ToList();
        foreach (var s in selections.Where(s => s.Market == "Fulltid" && !candidates.Contains(s)))
            candidates.Add(s);

        var scorers = WithPrices(BuildScorers(ev, offers, lm, um, lb, ub, model), offers, bookmakers);

        return new Prepared(ev, stats, model, sharp, lb, ub, candidates, scorers);
    }

    // ---------------------------------------------------------------------------
    // Hörnor, kort och skott på mål
    // ---------------------------------------------------------------------------

    /// <param name="TeamDispersion">Negativ binomial r för ett lags antal (null = Poisson).</param>
    /// <param name="TotalDispersion">r för matchens totala antal.</param>
    private sealed record CountMarket(
        string Kind, string Noun, string Title, long TotalId, long MostId,
        string TeamPrefix, string TeamSuffix, Func<MatchCounts, CountExpectation?> Expected,
        double? TeamDispersion, double? TotalDispersion);

    // Spridningen är skattad på två säsonger i tolv ligor (football-data.co.uk) med lagindex ur
    // föregående matcher: lagens hörnor varierar klart mer än Poisson, kort per lag inte alls.
    private static readonly CountMarket[] CountMarkets =
    [
        new("corners", "hörnor", "Hörnor", TotalCorners, MostCorners, "Antal hörnor för ", "", c => c.Corners, 10, 60),
        new("cards", "kort", "Kort", TotalCards, MostCards, "Antal kort - ", "", c => c.Cards, null, 30),
        new("shots", "skott på mål", "Skott på mål", TotalShotsOnTarget, MostShotsOnTarget,
            "Antal skott på mål av ", " (avgörs genom Opta Data)", c => c.ShotsOnTarget, 25, 100),
    ];

    /// <summary>
    /// Över/under (match och lag) och "flest" för hörnor, kort och skott på mål. Modellen är
    /// Poisson med förväntade antal ur MatchCounts; utan statistik används bara marknaden.
    /// </summary>
    private void AddCountSelections(EventInfo ev, List<Offer> offers, MatchCounts? counts, List<OddsetSelection> selections)
    {
        double wMarket = 1 - _wCount;
        double[] Blend(double[] market, double[]? model) =>
            model is null || _wCount <= 0 ? market : GoalModel.LogPool(market, wMarket, model, _wCount);

        void TwoWay(Offer offer, (double Line, Outcome Over, Outcome Under) t, string market,
            string overLabel, string underLabel, double? modelOver, string kind)
        {
            var mk = GoalModel.Devig([t.Over.Odds, t.Under.Odds]);
            double[]? md = modelOver is { } po ? [po, 1 - po] : null;
            var p = Blend(mk, md);
            selections.Add(Selection(offer, t.Over, market, overLabel, kind, mk[0], md?[0], p[0]));
            selections.Add(Selection(offer, t.Under, market, underLabel, kind, mk[1], md?[1], p[1]));
        }

        // Bara "Över" erbjuds (vanligt för skott på mål): marginalen kan inte räknas bort ur paret,
        // så marknadens chans skattas med en antagen marginal som för målskyttar.
        void OneSided(Offer offer, Outcome over, double line, string market, string label, double? modelOver, string kind)
        {
            double pm = Math.Min(0.97, 1 / over.Odds / (1 + _oneSidedMargin));
            double p = modelOver is { } mo && _wCount > 0
                ? GoalModel.LogPool([pm, 1 - pm], wMarket, [mo, 1 - mo], _wCount)[0]
                : pm;
            selections.Add(Selection(offer, over, market, label, kind, pm, modelOver, p));
        }

        foreach (var cm in CountMarkets)
        {
            var exp = counts is null ? null : cm.Expected(counts);
            foreach (var offer in offers)
            {
                var single = OverOnly(offer);
                if (offer.CriterionId == cm.TotalId && single is { } st)
                {
                    OneSided(offer, st.Over, st.Line, $"Antal {cm.Noun}", $"Över {Fmt(st.Line)} {cm.Noun}",
                        exp is null ? null : CountOver(exp.Total, st.Line, cm.TotalDispersion), cm.Kind);
                }
                else if (single is { } sto && TeamOf(offer.Label, cm, ev) is { } steam)
                {
                    bool home = steam == ev.Home;
                    OneSided(offer, sto.Over, sto.Line, $"{cm.Title} {steam}", $"{steam} över {Fmt(sto.Line)} {cm.Noun}",
                        exp is null ? null : CountOver(home ? exp.Home : exp.Away, sto.Line, cm.TeamDispersion), cm.Kind);
                }
                else if (offer.CriterionId == cm.TotalId && TwoWayLine(offer) is { } t)
                {
                    TwoWay(offer, t, $"Antal {cm.Noun}",
                        $"Över {Fmt(t.Line)} {cm.Noun}", $"Under {Fmt(t.Line)} {cm.Noun}",
                        exp is null ? null : CountOver(exp.Total, t.Line, cm.TotalDispersion), cm.Kind);
                }
                else if (TeamOf(offer.Label, cm, ev) is { } team && TwoWayLine(offer) is { } tt)
                {
                    bool home = team == ev.Home;
                    TwoWay(offer, tt, $"{cm.Title} {team}",
                        $"{team} över {Fmt(tt.Line)} {cm.Noun}", $"{team} under {Fmt(tt.Line)} {cm.Noun}",
                        exp is null ? null : CountOver(home ? exp.Home : exp.Away, tt.Line, cm.TeamDispersion), cm.Kind);
                }
                else if (offer.CriterionId == cm.MostId && offer.Outcomes.Count == 3)
                {
                    var o1 = offer.Outcomes.FirstOrDefault(x => x.Type == "OT_ONE");
                    var oX = offer.Outcomes.FirstOrDefault(x => x.Type == "OT_CROSS");
                    var o2 = offer.Outcomes.FirstOrDefault(x => x.Type == "OT_TWO");
                    if (o1 is null || oX is null || o2 is null) continue;
                    var mk = GoalModel.Devig([o1.Odds, oX.Odds, o2.Odds]);
                    var md = exp is null ? null : MostProbabilities(exp.Home, exp.Away, cm.TeamDispersion);
                    var p = Blend(mk, md);
                    var market = $"Flest {cm.Noun}";
                    string[] labels = [$"1 – {ev.Home} flest {cm.Noun}", "X – lika många", $"2 – {ev.Away} flest {cm.Noun}"];
                    var outs = new[] { o1, oX, o2 };
                    for (int i = 0; i < 3; i++)
                        selections.Add(Selection(offer, outs[i], market, labels[i], cm.Kind, mk[i], md?[i], p[i]));
                }
            }
        }
    }

    /// <summary>"Antal hörnor för Everton" → "Everton". Halvlekar och tidsintervall matchar inte lagnamnet.</summary>
    private static string? TeamOf(string label, CountMarket cm, EventInfo ev)
    {
        if (!label.StartsWith(cm.TeamPrefix, StringComparison.Ordinal) || !label.EndsWith(cm.TeamSuffix, StringComparison.Ordinal))
            return null;
        var team = label[cm.TeamPrefix.Length..^cm.TeamSuffix.Length].Trim();
        return team == ev.Home || team == ev.Away ? team : null;
    }

    public static double[] PoissonPmf(double mean, int max) => CountPmf(mean, null, max);

    /// <summary>
    /// Sannolikheter för 0..max. r = null ger Poisson, annars negativ binomial med samma
    /// medelvärde och varians mean + mean²/r.
    /// </summary>
    public static double[] CountPmf(double mean, double? r, int max)
    {
        var p = new double[max + 1];
        if (r is not double rr || rr <= 0)
        {
            p[0] = Math.Exp(-mean);
            for (int k = 1; k <= max; k++) p[k] = p[k - 1] * mean / k;
            return p;
        }
        double q = mean / (rr + mean);
        p[0] = Math.Pow(rr / (rr + mean), rr);
        for (int k = 1; k <= max; k++) p[k] = p[k - 1] * (k - 1 + rr) / k * q;
        return p;
    }

    /// <summary>P(X &gt; line) för X ~ Poisson(mean), line = halv linje (t.ex. 9,5).</summary>
    public static double PoissonOver(double mean, double line) => CountOver(mean, line, null);

    /// <summary>P(X &gt; line), med negativ binomial när r anges.</summary>
    public static double CountOver(double mean, double line, double? r)
    {
        int max = (int)Math.Floor(line);
        if (max < 0) return 1;
        return Math.Clamp(1 - CountPmf(mean, r, max).Sum(), 1e-6, 1 - 1e-6);
    }

    /// <summary>[hemma fler, lika, borta fler] för två oberoende antal.</summary>
    public static double[] MostProbabilities(double home, double away, double? r = null)
    {
        int max = (int)Math.Ceiling(Math.Max(home, away) * 4 + 20);
        var h = CountPmf(home, r, max);
        var a = CountPmf(away, r, max);
        double more = 0, equal = 0, less = 0;
        for (int i = 0; i <= max; i++)
            for (int j = 0; j <= max; j++)
            {
                double pr = h[i] * a[j];
                if (i > j) more += pr; else if (i == j) equal += pr; else less += pr;
            }
        double t = more + equal + less;
        return [more / t, equal / t, less / t];
    }

    /// <summary>
    /// Målskyttar. Vi har ingen egen spelardata, så Oddsets pris är utgångspunkten:
    ///   marknad: p = q / (1 + marginal), q = 1/odds (målskyttemarginalen är betydligt högre än för 1X2).
    ///   vår:     samma spelare, men lagets målintensitet skalas med vår λ i stället för marknadens:
    ///            p = 1 − (1 − p_marknad)^(λ_vår / λ_marknad).
    /// Spel på spelare som inte spelar annulleras hos Oddset, så listans summa kan inte användas
    /// för att räkna bort marginalen.
    /// </summary>
    private List<OddsetSelection> BuildScorers(
        EventInfo ev, List<Offer> offers, double lm, double um, double lb, double ub, PoissonResult? model)
    {
        if (ev.HomeTeamId is null) return [];

        var result = new List<OddsetSelection>();
        foreach (var offer in offers.Where(o => o.CriterionId == AnytimeScorer && o.Outcomes.Count == 1))
        {
            var o = offer.Outcomes[0];
            if (o.Participant is null || o.Odds <= 1.01) continue;
            bool isHome = o.TeamId == ev.HomeTeamId;
            double lMarket = isHome ? lm : um;

            double pm = Math.Min(0.95, 1 / o.Odds / (1 + _scorerMargin));
            double Scale(double lambda) => 1 - Math.Pow(1 - pm, lambda / lMarket);
            double? pd = model is null ? null : Scale(isHome ? model.LambdaHome : model.LambdaAway);
            double p = Scale(isHome ? lb : ub);

            result.Add(new OddsetSelection(
                $"{offer.Id}:{o.Id}", "Gör mål", $"{o.Participant} ({(isHome ? ev.Home : ev.Away)})", "player",
                (decimal)o.Odds, R(pm), pd is null ? null : R(pd.Value), R(p), Math.Round(p * o.Odds - 1, 4)));
        }

        return result.OrderByDescending(s => s.Probability).Take(ScorersPerMatch).ToList();
    }

    /// <summary>
    /// Lägger till de andra bolagens odds på varje spel. Utfallets id är detsamma hos alla, men typ, linje
    /// och spelare kontrolleras också – hellre ett saknat pris än ett pris för fel spel.
    /// </summary>
    private static List<OddsetSelection> WithPrices(List<OddsetSelection> selections, List<Offer> offers,
        Dictionary<string, Dictionary<long, BookmakerOutcome>>? bookmakers)
    {
        var own = new Dictionary<string, (Offer Offer, Outcome Outcome)>();
        foreach (var offer in offers)
            foreach (var o in offer.Outcomes)
                own[$"{offer.Id}:{o.Id}"] = (offer, o);

        return selections.Select(s =>
        {
            var prices = new List<BookmakerPrice> { new(BookmakerOddsService.Oddset, s.Odds, s.Ev) };
            if (own.TryGetValue(s.Id, out var mine))
                foreach (var (bookmaker, outcomes) in bookmakers ?? [])
                    if (outcomes.TryGetValue(mine.Outcome.Id, out var theirs)
                        && theirs.CriterionId == mine.Offer.CriterionId && theirs.Type == mine.Outcome.Type
                        && theirs.Line == mine.Outcome.Line && theirs.Participant == mine.Outcome.Participant)
                        prices.Add(new(bookmaker, (decimal)theirs.Odds, BookmakerOddsService.EvAt(s, theirs.Odds)));
            return s with { Prices = prices };
        }).ToList();
    }

    private static (double Line, Outcome Over)? OverOnly(Offer offer)
    {
        if (offer.Outcomes.Count != 1) return null;
        var over = offer.Outcomes[0];
        if (over.Type != "OT_OVER" || over.Line is not int line || line % 1000 != 500) return null;
        return (line / 1000.0, over);
    }

    private static (double Line, Outcome Over, Outcome Under)? TwoWayLine(Offer offer)
    {
        if (offer.Outcomes.Count != 2) return null;
        var over = offer.Outcomes.FirstOrDefault(x => x.Type == "OT_OVER");
        var under = offer.Outcomes.FirstOrDefault(x => x.Type == "OT_UNDER");
        if (over?.Line is not int line || under?.Line != line || line % 1000 != 500) return null;
        return (line / 1000.0, over, under);
    }

    private static OddsetSelection Selection(Offer offer, Outcome o, string market, string label, string kind,
        double pMarket, double? pModel, double p, double? pSharp = null, string? sharpKey = null) =>
        new($"{offer.Id}:{o.Id}", market, label, kind, (decimal)o.Odds,
            R(pMarket), pModel is null ? null : R(pModel.Value), R(p), Math.Round(p * o.Odds - 1, 4),
            pSharp is null ? null : R(pSharp.Value), sharpKey);

    private static double R(double p) => Math.Round(p, 4);

    private static string Fmt(double line) => line.ToString("0.0", Sv);

    // ---------------------------------------------------------------------------
    // Val av spel
    // ---------------------------------------------------------------------------

    private record ClaudePick(string SelectionId, double ProbabilityPct, string Confidence, string Reasoning);

    /// <summary>Tillåtna spel med valt bolags odds. Spel som bolaget saknar tas inte med.</summary>
    private static List<OddsetSelection> Allowed(Prepared p, HashSet<string> allowed, string? bookmaker) =>
        AtBookmaker(p.Candidates.Concat(p.Scorers), bookmaker).Where(s => allowed.Contains(BetType(s))).ToList();

    private static IEnumerable<OddsetSelection> AtBookmaker(IEnumerable<OddsetSelection> list, string? bookmaker) =>
        list.Select(s => BookmakerOddsService.At(s, bookmaker)).OfType<OddsetSelection>();

    private OddsetPick? FinalPick(Prepared p, ClaudePick? claude, HashSet<string> allowed, string? bookmaker)
    {
        var all = Allowed(p, allowed, bookmaker);
        if (all.Count == 0) return null;

        if (claude is not null && all.FirstOrDefault(s => s.Id == claude.SelectionId) is { } chosen)
        {
            double prob = chosen.Probability;
            double ev = chosen.Ev;
            if (chosen.Kind != "dnb")
            {
                double max = _maxClaudePp / 100;
                prob = Math.Clamp(claude.ProbabilityPct / 100, Math.Max(0.01, chosen.Probability - max),
                    Math.Min(0.99, chosen.Probability + max));
                ev = prob * (double)chosen.Odds - 1;
            }
            return new OddsetPick(chosen, "claude", R(prob), Math.Round(ev, 4), claude.Confidence, claude.Reasoning);
        }

        // Målskyttar har sällan över 30 % chans – där räcker en lägre gräns
        bool onlyPlayers = all.All(s => s.Kind == "player");
        double minProb = onlyPlayers ? MinScorerProbability : MinPickProbability;
        var pick = all
            .Where(s => s.Probability >= minProb)
            .OrderByDescending(s => s.Ev)
            .FirstOrDefault()
            ?? all.OrderByDescending(s => s.Probability).First();

        // För "pengarna tillbaka" är Probability chansen att inte förlora. Säkerheten gäller chansen att vinna.
        double win = WinProbability(pick);
        var confidence = win >= 0.6 ? "high" : win >= 0.42 ? "medium" : "low";
        var reasoning = pick.SharpProbability is not null && p.Sharp is not null
            ? $"Högst förväntat värde bland spel med minst {minProb:P0} chans: {p.Sharp.Source} ger " +
              $"{pick.SharpProbability:P0} mot Oddsets {pick.MarketProbability:P0}."
            : $"Högst förväntat värde bland spel med minst {minProb:P0} chans: " +
              $"vår bedömning {pick.Probability:P0} mot Oddsets {pick.MarketProbability:P0}.";
        if (p.Model is null) reasoning += " Statistik saknas, så bedömningen bygger bara på oddsen.";
        return new OddsetPick(pick, "model", pick.Probability, pick.Ev, confidence, reasoning);
    }

    /// <summary>
    /// Chansen att spelet vinner. För "pengarna tillbaka vid oavgjort" är Probability vinst + oavgjort och
    /// Ev = vinst × odds + oavgjort − 1, så vinstchansen går att lösa ut.
    /// </summary>
    public static double WinProbability(OddsetSelection s) =>
        s.Kind == "dnb" && s.Odds > 1
            ? Math.Clamp((s.Ev + 1 - s.Probability) / ((double)s.Odds - 1), 0, s.Probability)
            : s.Probability;

    private async Task<Dictionary<long, ClaudePick>> GetClaudePicksAsync(
        List<Prepared> matches, HashSet<string> allowed, string? bookmaker)
    {
        var usable = matches.Where(m => Allowed(m, allowed, bookmaker).Count > 0).ToList();
        if (!_useClaude || !_claude.IsConfigured || usable.Count == 0)
        {
            ClaudeStatus = "off";
            return [];
        }

        var key = $"oddset_claude_{string.Join(",", usable.Select(m => m.Event.Id).Order())}_{usable.Count(m => m.Stats is not null)}_{string.Join("+", allowed.Order())}_{bookmaker ?? BookmakerOddsService.Best}";
        if (_cache.TryGetValue(key, out Dictionary<long, ClaudePick>? cached) && cached is not null)
        {
            ClaudeStatus = "ok";
            return cached;
        }

        try
        {
            var json = await _claude.GetStructuredJsonAsync(SystemPrompt, BuildPrompt(usable, allowed, bookmaker), PickSchema);
            if (json is null)
            {
                ClaudeStatus = "refused";
                return [];
            }

            var result = new Dictionary<long, ClaudePick>();
            using var doc = JsonDocument.Parse(json);
            foreach (var m in doc.RootElement.GetProperty("picks").EnumerateArray())
            {
                if (!long.TryParse(m.GetProperty("eventId").GetString(), out var id)) continue;
                var p = m.GetProperty("probability").GetDouble();
                result[id] = new ClaudePick(
                    m.GetProperty("selectionId").GetString() ?? "",
                    double.IsFinite(p) ? p : 0,
                    m.GetProperty("confidence").GetString() ?? "medium",
                    m.GetProperty("reasoning").GetString() ?? "");
            }

            _cache.Set(key, result, ClaudeCache);
            ClaudeStatus = "ok";
            return result;
        }
        catch (Exception ex)
        {
            ClaudeStatus = AnalysisService.ClassifyClaudeError(ex);
            _logger.LogWarning(ex, "Claudes Oddset-val misslyckades ({Status}) – modellen väljer", ClaudeStatus);
            return [];
        }
    }

    private const string SystemPrompt = """
        Du är en erfaren och disciplinerad fotbollsanalytiker som hjälper till att välja spel på Oddset (Svenska Spel).
        För varje match får du spelbara utfall med odds (hos det spelbolag användaren valt, eller det högsta av flera)
        och tre sannolikheter i procent:
        - oddset: Oddsets egen bedömning med marginalen borttagen. Marknaden är i regel effektiv.
        - model: en Dixon-Coles-modell på xG/mål och ligasnitt (saknas om statistik inte fanns).
        - sharp: Betfair-börsens eller Pinnacles pris utan marginal (bara för vissa spel). Skarpa marknader har visat sig
          stämma med utfallen bättre än både Oddset och modellen.
        - ours: sharp när det finns, annars Oddsets bedömning. ev = förväntad avkastning i procent med ours.
          Positivt ev mot sharp är det mest pålitliga värdet; utan sharp är ev i regel negativt (bolagets marginal).
        Välj exakt ett spel per match: det du tror ger bäst långsiktigt värde med en rimlig träffchans.
        Undvik skrällar under cirka 25 % chans om inte underlaget är tydligt. Modellen vägs inte in i ours: i backtest över
        10 000 matcher förbättrade den inte marknadens sannolikheter. Använd den bara som bakgrund.
        Hörnor, kort och skott på mål: model är en Poissonmodell på lagens säsongssnitt mot ligasnittet. Den vet inget om
        domaren, laguppställningar eller matchens betydelse, som Oddset väger in – lita mer på marknaden där, särskilt för kort.
        Målskyttespel har högre marginal än resultat och mål. När målskyttar är tillåtna: välj en målskytt när en spelare
        i ett lag med höga förväntade mål är tydligt målfarlig (t.ex. given straffskytt eller lagets klart bästa anfallare).
        Spelarlistan är Oddsets aktuella. Statistiken (från football-data.co.uk) kan sakna de senaste dagarnas matcher och
        innehåller inga skador. Du har inga aktuella laguppställningar eller nyheter: hitta inte på skador,
        avstängningar eller form som inte finns i underlaget, och lita inte på minnet om vilka som spelar i vilket lag.
        """;

    private string BuildPrompt(List<Prepared> matches, HashSet<string> allowed, string? bookmaker)
    {
        static object Sel(OddsetSelection s) => new
        {
            id = s.Id,
            market = s.Market,
            selection = s.Label,
            odds = s.Odds,
            oddset = Math.Round(s.MarketProbability * 100, 1),
            model = s.ModelProbability is { } m ? Math.Round(m * 100, 1) : (double?)null,
            sharp = s.SharpProbability is { } sp ? Math.Round(sp * 100, 1) : (double?)null,
            ours = Math.Round(s.Probability * 100, 1),
            ev = Math.Round(s.Ev * 100, 1),
        };

        static object? Pair(CountExpectation? c) => c is null ? null : new { home = c.Home, away = c.Away };

        var payload = matches.Select(m => new
        {
            eventId = m.Event.Id.ToString(CultureInfo.InvariantCulture),
            match = $"{m.Event.Home} – {m.Event.Away}",
            league = m.Event.League,
            start = m.Event.Start.ToString("yyyy-MM-dd HH:mm 'UTC'"),
            expectedGoals = new { home = Math.Round(m.LambdaHome, 2), away = Math.Round(m.LambdaAway, 2) },
            modelExpectedGoals = m.Model is null ? null : new { home = m.Model.LambdaHome, away = m.Model.LambdaAway },
            statistics = m.Stats is null ? null : new
            {
                homeForm = m.Stats.HomeForm,
                homeFormAtHome = m.Stats.HomeFormHome,
                awayForm = m.Stats.AwayForm,
                awayFormAway = m.Stats.AwayFormAway,
                homeLeaguePos = m.Stats.HomeLeaguePosition,
                awayLeaguePos = m.Stats.AwayLeaguePosition,
                homeInjuries = m.Stats.HomeInjuries,
                awayInjuries = m.Stats.AwayInjuries,
                dataSource = m.Stats.Strength?.DataSource,
                dataUntil = m.Stats.DataUntil?.ToString("yyyy-MM-dd"),
                expectedCorners = Pair(m.Stats.Counts?.Corners),
                expectedCards = Pair(m.Stats.Counts?.Cards),
                expectedShotsOnTarget = Pair(m.Stats.Counts?.ShotsOnTarget),
            },
            selections = AtBookmaker(m.Candidates, bookmaker)
                .Where(s => allowed.Contains(BetType(s)))
                .GroupBy(BetType)
                .SelectMany(g => g.Take(PromptSelectionsPerType)
                    .Concat(g.Where(s => s.Market == "Fulltid")).Distinct())
                .Select(Sel),
            goalscorers = allowed.Contains("player") ? AtBookmaker(m.Scorers, bookmaker).Take(10).Select(Sel) : null,
        });

        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });

        var wanted = string.Join(", ", allowed.Order().Select(t => t switch
        {
            "result" => "resultat (1X2, dubbelchans, pengarna tillbaka)",
            "goals" => "mål (över/under, båda lagen gör mål, lagets mål, handikapp)",
            "corners" => "hörnor",
            "cards" => "kort",
            "shots" => "skott på mål",
            _ => "målskyttar",
        }));
        var focus = allowed.Count == 1 && allowed.Contains("player")
            ? "Användaren vill bara spela målskyttar: välj den målskytt per match som du tror mest på."
            : $"Användaren vill ha spel av typen: {wanted}. Variera gärna mellan typerna när värdet är likvärdigt.";

        return $"""
            {focus}

            Matcher:
            {json}

            Returnera ett val per match: eventId, selectionId (id ur selections eller goalscorers),
            probability (din egen bedömning i procent att spelet går in – för "Pengarna tillbaka vid oavgjort"
            chansen att inte förlora insatsen), confidence (high, medium eller low) och
            reasoning: högst två meningar på svenska om varför just det spelet.
            """;
    }

    private static readonly Dictionary<string, JsonElement> PickSchema = new()
    {
        ["type"] = JsonSerializer.SerializeToElement("object"),
        ["properties"] = JsonSerializer.SerializeToElement(new
        {
            picks = new
            {
                type = "array",
                items = new
                {
                    type = "object",
                    properties = new
                    {
                        eventId = new { type = "string" },
                        selectionId = new { type = "string" },
                        probability = new { type = "number" },
                        confidence = new { type = "string", @enum = new[] { "high", "medium", "low" } },
                        reasoning = new { type = "string" },
                    },
                    required = new[] { "eventId", "selectionId", "probability", "confidence", "reasoning" },
                    additionalProperties = false,
                },
            },
        }),
        ["required"] = JsonSerializer.SerializeToElement(new[] { "picks" }),
        ["additionalProperties"] = JsonSerializer.SerializeToElement(false),
    };
}
