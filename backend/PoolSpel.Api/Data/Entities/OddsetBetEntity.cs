namespace PoolSpel.Api.Data.Entities;

/// <summary>En kupong som användaren faktiskt har lagt hos ett spelbolag.</summary>
public class OddsetBetEntity
{
    public int Id { get; set; }
    /// <summary>Skapas i klienten så att ett omskickat sparanrop inte ger dubbletter.</summary>
    public string ClientKey { get; set; } = "";
    /// <summary>Nyckel för kända bolag ("betmgm", "oddset" …), annars namnet som användaren skrev.</summary>
    public string Bookmaker { get; set; } = "";
    public DateTime PlacedAt { get; set; }
    public decimal StakePerRow { get; set; }
    /// <summary>Matcher per rad, t.ex. "2,3" = alla dubblar och tripplar.</summary>
    public string Sizes { get; set; } = "1";
    public List<OddsetBetLegEntity> Legs { get; set; } = [];
}

/// <summary>Ett spel på kupongen. Okända värden är null, aldrig 0.</summary>
public class OddsetBetLegEntity
{
    public int Id { get; set; }
    public int BetId { get; set; }
    public OddsetBetEntity Bet { get; set; } = null!;
    public int Position { get; set; }

    public long EventId { get; set; }
    public string SelectionId { get; set; } = "";
    public string HomeTeam { get; set; } = "";
    public string AwayTeam { get; set; } = "";
    public string League { get; set; } = "";
    public string LeaguePath { get; set; } = "";
    /// <summary>Engelska lagnamn, för att hitta matchen hos den skarpa källan.</summary>
    public string? EnglishHome { get; set; }
    public string? EnglishAway { get; set; }
    public DateTime Start { get; set; }

    public string Market { get; set; } = "";
    public string Label { get; set; } = "";
    public string Kind { get; set; } = "";
    public decimal Odds { get; set; }
    /// <summary>Appens bedömning när kupongen sparades. null = spelet lades in för hand.</summary>
    public double? Probability { get; set; }

    /// <summary>Utfallet hos den skarpa källan (se SharpSelection), null om källan saknar marknaden.</summary>
    public string? SharpKey { get; set; }
    public double? SharpFairOdds { get; set; }
    public string? SharpSource { get; set; }
    public DateTime? SharpAt { get; set; }

    public string? NewsVerdict { get; set; }
    public string? NewsReason { get; set; }
    public string? NewsSource { get; set; }
    public DateTime? NewsCheckedAt { get; set; }

    /// <summary>null = öppet, annars "won", "lost", "void" eller "refund" (se OddsetSettlement).</summary>
    public string? Result { get; set; }

    /// <summary>Senaste skarpa priset före avspark. Ett stängningspris bara om det togs nära avspark.</summary>
    public double? ClosingFairOdds { get; set; }
    public string? ClosingSource { get; set; }
    public DateTime? ClosingAt { get; set; }
    /// <summary>Varför senaste försöket inte gav något pris (se ClosingLine).</summary>
    public string? ClosingNote { get; set; }
}

/// <summary>Logg över automatiska hämtningar av stängningspriser, för budgeten hos odds-API:t.</summary>
public class OddsetClosingFetchEntity
{
    public int Id { get; set; }
    public string LeaguePath { get; set; } = "";
    public DateTime FetchedAt { get; set; }
    public bool Ok { get; set; }
    public int Credits { get; set; }
}
