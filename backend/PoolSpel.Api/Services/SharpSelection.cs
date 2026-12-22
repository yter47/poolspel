using System.Globalization;

namespace PoolSpel.Api.Services;

/// <summary>Rättvis chans för ett utfall hos den skarpa källan. Rättvist odds = 1 / Probability.</summary>
public sealed record SharpFair(double Probability, string Source, DateTime UpdatedAt)
{
    public double Odds => 1 / Probability;
}

/// <summary>
/// Nyckel för de utfall som den skarpa källan har pris på: "1x2:1", "dc:1X", "dnb:2", "ou:over:2.5".
/// Dubbelchans och pengarna tillbaka räknas ur 1X2. Övriga marknader (hörnor, kort, målskyttar,
/// handikapp, båda lagen gör mål, lagens mål) hämtas inte från källan och får ingen nyckel.
/// </summary>
public static class SharpSelection
{
    public static string OverUnder(bool over, double line) =>
        $"ou:{(over ? "over" : "under")}:{line.ToString(CultureInfo.InvariantCulture)}";

    public static bool IsValid(string key) => key is "1x2:1" or "1x2:X" or "1x2:2" or "dc:1X" or "dc:12" or "dc:X2"
        or "dnb:1" or "dnb:2" || Line(key) is not null;

    private static (bool Over, double Line)? Line(string key)
    {
        var p = key.Split(':');
        return p is ["ou", "over" or "under", _] && double.TryParse(p[2], NumberStyles.AllowDecimalPoint,
                   CultureInfo.InvariantCulture, out var line) && line is > 0 and < 20 && line % 1 == 0.5
            ? (p[1] == "over", line) : null;
    }

    /// <summary>
    /// Null om källan saknar priset. För pengarna tillbaka är chansen given att matchen inte slutar oavgjort,
    /// så att 1/p är det odds där spelet varken går plus eller minus.
    /// </summary>
    public static SharpFair? Fair(SharpPrices prices, string? key)
    {
        if (key is null) return null;
        if (Line(key) is { } l)
        {
            if (!prices.OverByLine.TryGetValue(l.Line, out var over)) return null;
            var (source, updated) = prices.LineSources?.GetValueOrDefault(l.Line) ?? (prices.Source, prices.UpdatedAt);
            return Create(l.Over ? over : 1 - over, source, updated);
        }
        if (prices.OneXTwo is not { Length: 3 } p) return null;
        double? probability = key switch
        {
            "1x2:1" => p[0],
            "1x2:X" => p[1],
            "1x2:2" => p[2],
            "dc:1X" => p[0] + p[1],
            "dc:12" => p[0] + p[2],
            "dc:X2" => p[1] + p[2],
            "dnb:1" => p[0] / (p[0] + p[2]),
            "dnb:2" => p[2] / (p[0] + p[2]),
            _ => null,
        };
        return probability is { } pr ? Create(pr, prices.Source, prices.UpdatedAt) : null;
    }

    private static SharpFair? Create(double p, string source, DateTime updated) =>
        p is > 0 and < 1 ? new SharpFair(p, source, updated) : null;
}
