using System.Net;

namespace PoolSpel.Api.Services;

/// <summary>Tolkar fel från Svenska Spels API och hur länge bakgrundsjobben ska vänta efter dem.</summary>
public static class ApiFailure
{
    /// <summary>Så länge görs inga automatiska anrop alls när Svenska Spel säger ifrån.</summary>
    public static readonly TimeSpan BlockedPause = TimeSpan.FromHours(12);

    private static readonly TimeSpan FirstRetry = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan MaxRetry = TimeSpan.FromHours(1);

    /// <summary>Svenska Spel nekar anropet eller vill ha färre anrop.</summary>
    public static bool IsBlocked(Exception ex) =>
        HttpError(ex)?.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests;

    /// <summary>Inget svar alls, t.ex. innan nätet är uppe när datorn vaknat, eller för att tiden gick ut.</summary>
    public static bool IsOffline(Exception ex) =>
        HttpError(ex) is { StatusCode: null } || Find<TimeoutException>(ex) is not null;

    /// <summary>
    /// 2, 4, 8 … minuter, högst en timme. Ett viktigt klockslag (steget närmast spelstopp)
    /// får ett försök även om väntan annars hade gått förbi det.
    /// </summary>
    public static DateTime RetryAt(DateTime now, int failures, DateTime? important = null)
    {
        var wait = FirstRetry * Math.Pow(2, Math.Clamp(failures - 1, 0, 10));
        var retry = now + (wait < MaxRetry ? wait : MaxRetry);
        return important > now && important < retry ? important.Value : retry;
    }

    private static HttpRequestException? HttpError(Exception ex) => Find<HttpRequestException>(ex);

    private static T? Find<T>(Exception? ex) where T : Exception
    {
        for (; ex is not null; ex = ex.InnerException)
            if (ex is T found) return found;
        return null;
    }
}
