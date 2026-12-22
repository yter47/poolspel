using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using PoolSpel.Api.HttpClients;
using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

/// <summary>
/// Nyhetskoll av plusspel med Claude och webbsökning – ett valfritt extra lager ovanpå värdesökningen.
///
/// Claude ändrar inte chanser eller värde: börsens pris är det enda som har visat sig stämma
/// historiskt. Claude letar bara efter konkreta nyheter (skador, avstängningar, startelvor,
/// rotation) som börsen kanske inte hunnit prisa in, och flaggar spelet OK / Varning / Avstå.
///
/// Två anrop: först webbsökning med fritextsvar, sedan ett billigt anrop utan verktyg som gör
/// om anteckningarna till JSON (strukturerad output går inte ihop med webbsökningens citat).
/// Varje bedömning sparas i data/nyhetskoll.jsonl så att flaggorna kan utvärderas mot utfallen.
/// </summary>
public class NewsCheckService(
    ClaudeClient claude, IMemoryCache cache, IConfiguration configuration, IWebHostEnvironment env,
    ILogger<NewsCheckService> logger)
{
    public const int MaxBets = 10;
    private const int MaxSearches = 10;
    private static readonly TimeSpan VerdictCache = TimeSpan.FromMinutes(30);
    private static readonly SemaphoreSlim LogLock = new(1, 1);

    /// <summary>Pris i USD per miljon tokens (in, ut) för modeller vi känner till.</summary>
    private static readonly Dictionary<string, (double In, double Out)> Prices = new()
    {
        ["claude-opus-5-5"] = (4.0, 20.0),
        ["claude-sonnet-5-5"] = (2.0, 10.0),
        ["claude-fable-5-2"] = (8.0, 40.0),
    };
    private const double UsdPerSearch = 0.01;

    public bool Enabled => claude.IsConfigured && configuration.GetValue("Model:UseClaude", true);

    public async Task<NewsCheckResult> CheckAsync(IReadOnlyList<NewsCheckBet> input)
    {
        var bets = input
            .DistinctBy(b => (b.EventId, b.SelectionId))
            .Take(MaxBets)
            .Select(Clean)
            .ToList();
        if (bets.Count == 0) return new NewsCheckResult([], "ok", 0, 0);
        if (!Enabled) return new NewsCheckResult([], "off", 0, null);

        // Redan kollade spel (senaste 30 min) kostar inget
        var verdicts = new List<NewsVerdict>();
        var todo = new List<NewsCheckBet>();
        foreach (var b in bets)
        {
            if (cache.TryGetValue(Key(b), out NewsVerdict? v) && v is not null) verdicts.Add(v);
            else todo.Add(b);
        }
        if (todo.Count == 0) return new NewsCheckResult(verdicts, "ok", 0, 0);

        int matches = todo.Select(b => b.EventId).Distinct().Count();
        try
        {
            var research = await claude.ResearchAsync(
                ResearchSystem, ResearchPrompt(todo), Math.Min(MaxSearches, matches + 2));
            if (research is null) return new NewsCheckResult(verdicts, "refused", 0, null);

            var (json, inTokens, outTokens) = await claude.GetStructuredJsonWithUsageAsync(
                ConvertSystem, ConvertPrompt(todo, research.Text), VerdictSchema);

            double? cost = Prices.TryGetValue(claude.Model, out var p)
                ? (research.InputTokens + inTokens) * p.In / 1e6
                  + (research.OutputTokens + outTokens) * p.Out / 1e6
                  + research.Searches * UsdPerSearch
                : null;

            var now = DateTime.UtcNow;
            var parsed = Parse(json, todo, now);
            foreach (var v in parsed.Where(v => v.Verdict != "unknown"))
                cache.Set(Key(v.EventId, v.SelectionId), v, VerdictCache);
            verdicts.AddRange(parsed);

            await LogAsync(todo, parsed, research.Model, research.Searches, cost);
            return new NewsCheckResult(verdicts, json is null ? "refused" : "ok", research.Searches, cost);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Nyhetskollen misslyckades");
            return new NewsCheckResult(verdicts, AnalysisService.ClassifyClaudeError(ex), 0, null);
        }
    }

    private static string Key(NewsCheckBet b) => Key(b.EventId, b.SelectionId);
    private static string Key(long eventId, string selectionId) => $"news_{eventId}_{selectionId}";

    /// <summary>Begränsar fritext från klienten innan den hamnar i prompten.</summary>
    private static NewsCheckBet Clean(NewsCheckBet b)
    {
        static string Cut(string? s, int max) =>
            new string((s ?? "").Where(c => !char.IsControl(c)).Take(max).ToArray()).Trim();
        return b with
        {
            SelectionId = Cut(b.SelectionId, 40), HomeTeam = Cut(b.HomeTeam, 60), AwayTeam = Cut(b.AwayTeam, 60),
            League = Cut(b.League, 60), Market = Cut(b.Market, 60), Label = Cut(b.Label, 80),
        };
    }

    // ---------------------------------------------------------------------------
    // Prompter
    // ---------------------------------------------------------------------------

    private const string ResearchSystem = """
        Du granskar fotbollsspel åt en svensk spelare inför avspark. Varje spel har redan ett
        rättvist pris från Betfair-börsen (eller Pinnacle), och Oddset betalar lite mer än det.
        Börsens pris är väl kalibrerat och väger redan in allt som var allmänt känt när oddsen sattes.

        Din uppgift är INTE att räkna om chanserna. Sök på webben efter konkreta, aktuella nyheter
        om varje match: skador, avstängningar, väntade eller presenterade startelvor, rotation inför
        viktigare matcher, tränarbyten, och annat som påverkar just det valda spelet. Avgör om
        något talar för att spelet är sämre än börsens pris säger – till exempel en nyhet som är
        nyare än oddsen, eller en nyckelspelare som saknas och påverkar just det här utfallet.

        Bedömning per spel:
        - OK: inga relevanta nyheter, eller nyheter som var kända sedan länge (redan inprisade).
        - VARNING: osäkra eller färska uppgifter som kan påverka spelet.
        - AVSTÅ: konkreta, bekräftade nyheter som klart talar emot spelet.
        Var återhållsam: utan konkret nyhet från en källa är svaret OK. Hitta aldrig på uppgifter.
        Sök effektivt – en sökning per match räcker oftast.

        Svara på svenska. Skriv för varje spel: spelets id, bedömningen, en mening om varför
        och adressen till den viktigaste källan (om någon).
        """;

    /// <summary>Spelen visas per match men numreras efter platsen i listan, precis som <see cref="Parse"/> läser svaret.</summary>
    public static string ResearchPrompt(List<NewsCheckBet> bets)
    {
        var sv = CultureInfo.GetCultureInfo("sv-SE");
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture,
            $"Tid nu: {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC.");
        sb.AppendLine();
        foreach (var match in bets.Select((bet, i) => (Bet: bet, Id: i + 1)).GroupBy(x => x.Bet.EventId))
        {
            var first = match.First().Bet;
            sb.AppendLine(CultureInfo.InvariantCulture,
                $"Match: {first.HomeTeam} – {first.AwayTeam} ({first.League}), avspark {first.Start:yyyy-MM-dd HH:mm} UTC");
            foreach (var (b, id) in match)
            {
                var sharp = b.SharpProbability is { } s ? $"börsens chans {s.ToString("P0", sv)}" : "inget börspris (bara modell)";
                sb.AppendLine(CultureInfo.InvariantCulture,
                    $"  Spel b{id}: {b.Market} – {b.Label}, Oddset-odds {b.Odds.ToString("0.00", sv)}, {sharp}, värde {b.Ev.ToString("+0.0%;-0.0%", sv)}");
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private const string ConvertSystem = """
        Gör om granskningsanteckningarna till JSON. Ta bara med det som står i anteckningarna –
        hitta inte på något. verdict: "ok", "warning" eller "avoid" (OK / VARNING / AVSTÅ).
        Saknas ett spel i anteckningarna: "unknown". reason: en kort mening på svenska.
        source: källans adress, eller tom sträng om ingen finns.
        """;

    private static string ConvertPrompt(List<NewsCheckBet> bets, string notes)
    {
        var sb = new StringBuilder("Spel som ska ha en bedömning: ");
        sb.AppendJoin(", ", bets.Select((_, i) => $"b{i + 1}"));
        sb.AppendLine().AppendLine().AppendLine("Anteckningar:").AppendLine(notes);
        return sb.ToString();
    }

    private static readonly Dictionary<string, JsonElement> VerdictSchema = new()
    {
        ["type"] = JsonSerializer.SerializeToElement("object"),
        ["properties"] = JsonSerializer.SerializeToElement(new
        {
            verdicts = new
            {
                type = "array",
                items = new
                {
                    type = "object",
                    properties = new
                    {
                        id = new { type = "string" },
                        verdict = new { type = "string", @enum = new[] { "ok", "warning", "avoid", "unknown" } },
                        reason = new { type = "string" },
                        source = new { type = "string" },
                    },
                    required = new[] { "id", "verdict", "reason", "source" },
                    additionalProperties = false,
                },
            },
        }),
        ["required"] = JsonSerializer.SerializeToElement(new[] { "verdicts" }),
        ["additionalProperties"] = JsonSerializer.SerializeToElement(false),
    };

    /// <summary>Kopplar tillbaka b1, b2 … till spelen. Spel utan bedömning blir "unknown".</summary>
    public static List<NewsVerdict> Parse(string? json, List<NewsCheckBet> bets, DateTime now)
    {
        var byId = new Dictionary<string, (string Verdict, string Reason, string? Source)>();
        if (json is not null)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                foreach (var v in doc.RootElement.GetProperty("verdicts").EnumerateArray())
                {
                    var id = v.GetProperty("id").GetString() ?? "";
                    var verdict = v.GetProperty("verdict").GetString() ?? "unknown";
                    var source = v.GetProperty("source").GetString();
                    byId[id.Trim().ToLowerInvariant()] = (
                        verdict is "ok" or "warning" or "avoid" ? verdict : "unknown",
                        v.GetProperty("reason").GetString() ?? "",
                        Uri.TryCreate(source, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? source : null);
                }
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                // Ogiltigt svar → alla spel blir "unknown"
            }
        }

        return bets.Select((b, i) => byId.TryGetValue($"b{i + 1}", out var v)
                ? new NewsVerdict(b.EventId, b.SelectionId, v.Verdict, v.Reason, v.Source, now)
                : new NewsVerdict(b.EventId, b.SelectionId, "unknown", "Claude hann inte bedöma spelet.", null, now))
            .ToList();
    }

    // ---------------------------------------------------------------------------
    // Logg för senare utvärdering
    // ---------------------------------------------------------------------------

    private async Task LogAsync(List<NewsCheckBet> bets, List<NewsVerdict> verdicts, string model, int searches, double? cost)
    {
        try
        {
            var path = Path.Combine(env.ContentRootPath,
                configuration["Oddset:NewsLogPath"] is { Length: > 0 } p ? p : "data/nyhetskoll.jsonl");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var lines = bets.Zip(verdicts, (b, v) => JsonSerializer.Serialize(new
            {
                checkedAt = v.CheckedAt, model, searches, costUsd = cost,
                b.EventId, b.SelectionId, b.HomeTeam, b.AwayTeam, b.League, b.Start, b.Market, b.Label,
                b.Odds, b.Probability, b.SharpProbability, b.Ev,
                v.Verdict, v.Reason, v.Source,
            }));
            await LogLock.WaitAsync();
            try { await File.AppendAllLinesAsync(path, lines); }
            finally { LogLock.Release(); }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Kunde inte spara nyhetskollen i loggen");
        }
    }
}
