namespace PoolSpel.Api.Services;

/// <param name="PayoutSoFar">Utbetalning från de rader som är avgjorda.</param>
public sealed record SettlementResult(int Rows, decimal TotalStake, int UndecidedRows, decimal PayoutSoFar)
{
    public bool Settled => UndecidedRows == 0;

    /// <summary>Insatsen på de rader som är avgjorda.</summary>
    public decimal DecidedStake => Rows == 0 ? 0 : TotalStake / Rows * (Rows - UndecidedRows);
}

/// <summary>
/// Rättar en kupong rad för rad. En rad med ett förlorat spel ger 0. Ogiltiga och återbetalda spel räknas
/// med odds 1,00, så en rad där allt är ogiltigt ger insatsen tillbaka. En rad är avgjord så snart ett spel
/// i den är förlorat, även om andra matcher återstår.
/// </summary>
public static class OddsetSettlement
{
    public const string Won = "won";
    public const string Lost = "lost";
    /// <summary>Ogiltigt spel: inställd match, spelare som inte startade m.m.</summary>
    public const string Void = "void";
    /// <summary>Insatsen tillbaka enligt spelets villkor: oavgjort i "Pengarna tillbaka vid oavgjort".</summary>
    public const string Refund = "refund";

    public static bool CanRefund(string kind) => kind == "dnb";

    public static bool IsValid(string? result, string kind) =>
        result is null or Won or Lost or Void || (result == Refund && CanRefund(kind));

    public static SettlementResult Settle(
        IReadOnlyList<(decimal Odds, string? Result)> legs, IReadOnlyCollection<int> sizes, decimal stakePerRow)
    {
        int rows = 0, undecided = 0;
        decimal payout = 0;
        for (int mask = 1; mask < 1 << legs.Count; mask++)
        {
            if (!sizes.Contains(System.Numerics.BitOperations.PopCount((uint)mask))) continue;
            rows++;
            bool lost = false, open = false;
            decimal odds = 1;
            for (int i = 0; i < legs.Count; i++)
            {
                if ((mask & (1 << i)) == 0) continue;
                switch (legs[i].Result)
                {
                    case Lost: lost = true; break;
                    case Won: odds *= legs[i].Odds; break;
                    case Void or Refund: break;
                    default: open = true; break;
                }
            }
            if (lost) continue;
            if (open) undecided++;
            else payout += Math.Round(stakePerRow * odds, 2, MidpointRounding.AwayFromZero);
        }
        return new SettlementResult(rows, rows * stakePerRow, undecided, payout);
    }
}
