/**
 * Odds för de tre möjliga utfall: hemmaseger (1), oavgjort (X), bortaseger (2).
 */
export interface Odds {
  home: number;
  draw: number;
  away: number;
}

/**
 * Spelarnas procentuella fördelning på de tre utfallen.
 */
export interface Distribution {
  home: number;
  draw: number;
  away: number;
}

/**
 * Representerar en match i en omgång.
 */
export interface Match {
  eventNumber: number;
  homeTeam: string;
  awayTeam: string;
  startTime: string; // ISO 8601
  odds: Odds;
  distribution: Distribution | null;
}
