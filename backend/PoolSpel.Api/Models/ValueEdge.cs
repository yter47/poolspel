namespace PoolSpel.Api.Models;

/// <summary>
/// Skillnaden (i procentenheter) mellan statistisk sannolikhet och publikens fördelning.
/// Positivt värde = folket underspelar detta utfall.
/// </summary>
public record ValueEdge(double Home, double Draw, double Away);

/// <summary>
/// Värdekvot p / folkets andel. Det här är måttet som faktiskt styr utdelningen i poolspel:
/// en rads utdelning är ungefär omvänt proportionell mot Π(folkets andel), så kvoterna
/// multipliceras längs raden. 1.0 = rättvist spelat, 2.0 = utfallet är dubbelt så troligt
/// som folket tror.
/// </summary>
public record ValueRatio(double Home, double Draw, double Away);
