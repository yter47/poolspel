namespace PoolSpel.Api.Models;

/// <summary>
/// Möjliga utfall för en match i poolspel.
/// </summary>
public enum Outcome
{
    /// <summary>Hemmaseger</summary>
    Home = 1,
    /// <summary>Oavgjort</summary>
    Draw = 2,
    /// <summary>Bortaseger</summary>
    Away = 3
}
