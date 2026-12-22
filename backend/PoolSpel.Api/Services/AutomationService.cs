namespace PoolSpel.Api.Services;

/// <summary>
/// Bakgrundsjobbet: sparar öppna omgångar före spelstopp och rättar avgjorda omgångar.
/// Stängs av med Automation:Enabled = false i appsettings.
///
/// Klockan jämförs varje minut i stället för att vänta en lång stund i taget, så att jobbet kommer
/// ikapp direkt när datorn vaknar. Utan något på tur görs varken anrop eller databasfrågor.
/// Allt körs i tur och ordning, och fel stannar här så att de aldrig når resten av appen.
/// </summary>
public class AutomationService(
    IServiceScopeFactory scopes,
    IConfiguration configuration,
    TimeProvider clock,
    ILogger<AutomationService> logger) : BackgroundService
{
    private static readonly TimeSpan StartDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan TickInterval = TimeSpan.FromMinutes(1);
    private const int MaxMissingRetries = 3;

    private readonly SnapshotJob[] _snapshotJobs = [new("stryktipset"), new("europatipset")];
    private readonly Job _settlementJob = new("rättning");
    private DateTime _pausedUntil = DateTime.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(StartDelay, clock, stoppingToken);
            while (true)
            {
                await RunDueAsync(stoppingToken);
                await Task.Delay(TickInterval, clock, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Appen stängs
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Bakgrundsjobbet stannade. Appen fungerar som vanligt, men inget sparas eller rättas automatiskt.");
        }
    }

    /// <summary>Kör det som står på tur just nu.</summary>
    public async Task RunDueAsync(CancellationToken ct)
    {
        // Spelstopp går inte att ta igen, så bilderna går före rättningen
        foreach (var job in _snapshotJobs)
            await RunAsync(job, services => SnapshotAsync(job, services, ct), ct);
        await RunAsync(_settlementJob, services => services.GetRequiredService<RoundSettlementService>().SettleNextAsync(), ct);
    }

    private async Task RunAsync(Job job, Func<IServiceProvider, Task<DateTime>> run, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var now = Now;
        if (!Enabled || now < _pausedUntil || now < job.NextRun) return;

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            job.NextRun = await run(scope.ServiceProvider);
            job.Failures = 0;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            job.Failures++;
            if (ApiFailure.IsBlocked(ex))
                job.NextRun = _pausedUntil = Now + ApiFailure.BlockedPause;
            else
                job.NextRun = ApiFailure.RetryAt(Now, job.Failures, job.NextImportant(Now));
            logger.LogWarning("Bakgrundsjobbet för {Job} misslyckades ({Error}). Nytt försök tidigast {NextRun:u}.",
                job.Name, ex.Message, job.NextRun);
        }
    }

    private async Task<DateTime> SnapshotAsync(SnapshotJob job, IServiceProvider services, CancellationToken ct)
    {
        var snapshots = services.GetRequiredService<RoundSnapshotService>();
        if (!job.Planned)
        {
            var known = await snapshots.GetKnownRoundsAsync(job.Name, ct);
            var now = Now;
            var first = SnapshotPlanner.FirstCheck(known, now);
            job.Open = known.Select(r => r.Draw).ToList();
            job.Planned = true;
            if (first > now) return first;
        }

        var check = await snapshots.CheckAsync(job.Name, ct);
        var missing = SnapshotPlanner.Missing(job.Open, check.Open, check.FetchedAt);
        job.Open = [.. check.Open, .. missing];
        var next = SnapshotPlanner.NextCheck(job.Open.Select(d => d.CloseTime), check.FetchedAt);

        // Fråga om några gånger, men en omgång som verkligen är borta ska inte ge anrop i dagar
        if (missing.Count == 0 || job.MissingRetries >= MaxMissingRetries)
        {
            job.MissingRetries = 0;
            return next;
        }
        job.MissingRetries++;
        logger.LogWarning("{Game} {DrawNumbers} saknas i svaret från Svenska Spel fast spelstopp inte har passerat.",
            job.Name, string.Join(", ", missing.Select(d => d.DrawNumber)));
        var retry = ApiFailure.RetryAt(check.FetchedAt, job.MissingRetries);
        return retry < next ? retry : next;
    }

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>Läses varje gång. Ett värde som inte går att tolka räknas som avstängt.</summary>
    private bool Enabled => configuration["Automation:Enabled"] is not { } value || (bool.TryParse(value, out var on) && on);

    private class Job(string name)
    {
        public string Name => name;
        public DateTime NextRun { get; set; } = DateTime.MinValue;
        public int Failures { get; set; }
        public virtual DateTime? NextImportant(DateTime now) => null;
    }

    private sealed class SnapshotJob(string game) : Job(game)
    {
        public bool Planned { get; set; }
        public List<OpenDraw> Open { get; set; } = [];
        public int MissingRetries { get; set; }
        public override DateTime? NextImportant(DateTime now) =>
            Open.Select(d => SnapshotPlanner.NextStage(d.CloseTime, now)).Min();
    }
}
