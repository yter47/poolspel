import { GameType } from './draw.model';

export interface LiveMatch {
  eventNumber: number;
  homeTeam: string;
  awayTeam: string;
  start: string | null;
  state: 'waiting' | 'live' | 'finished';
  /** Svenska Spels text, t.ex. "Slut" eller "Uppskjuten". */
  status: string | null;
  homeScore: number | null;
  awayScore: number | null;
  /** Tecknet som ställningen ger just nu. */
  sign: string | null;
  selected: string[];
}

export interface LiveCoupon {
  systemId: number;
  name: string;
  game: GameType;
  drawNumber: string;
  costSek: number;
  /** Rätt på bästa raden om alla påbörjade matcher slutade så här. */
  correctNow: number;
  maxPossible: number;
  started: number;
  finished: number;
  /** null = ställningen har inte gått att hämta. */
  fetchedAt: string | null;
  stale: boolean;
  matches: LiveMatch[];
}

/** closing = stänger snart utan spelat system, unmarked = stängd utan markering, results = dagboksspel utan resultat. */
export interface TodoItem {
  kind: 'closing' | 'unmarked' | 'results';
  key: string;
  count: number;
  game: GameType | null;
  drawNumber: string | null;
  closeTime: string | null;
}
