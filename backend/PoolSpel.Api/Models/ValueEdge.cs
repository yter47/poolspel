namespace PoolSpel.Api.Models;

/// <summary>
/// Skillnaden (i procentenheter) mellan statistisk sannolikhet och publikens fördelning.
/// Positivt värde = folket underspelar detta utfall = potentiellt värde.
/// </summary>
public record ValueEdge(double Home, double Draw, double Away);
