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

    private static async Task<DateTime> SnapshotAsync(SnapshotJob job, IServiceProvider services, CancellationToken ct)
    {
        var snapshots = services.GetRequiredService<RoundSnapshotService>();
        if (!job.Planned)
        {
            var known = await snapshots.GetKnownRoundsAsync(job.Name, ct);
            var now = services.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
            var first = SnapshotPlanner.FirstCheck(known, now);
            job.OpenCloseTimes = known.Select(r => r.CloseTime).ToList();
            job.Planned = true;
            if (first > now) return first;
        }

        var check = await snapshots.CheckAsync(job.Name, ct);
        job.OpenCloseTimes = check.OpenCloseTimes;
        return SnapshotPlanner.NextCheck(check.OpenCloseTimes, check.FetchedAt);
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
        public List<DateTime> OpenCloseTimes { get; set; } = [];
        public override DateTime? NextImportant(DateTime now) =>
            OpenCloseTimes.Select(c => SnapshotPlanner.NextStage(c, now)).Min();
    }
}
