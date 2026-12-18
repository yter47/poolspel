import { Match } from './match.model';

/**
 * Representerar en omgång (draw) i Stryktipset eller Europatipset.
 */
export interface Draw {
  drawNumber: string;
  game: string;
  closeTime: string; // ISO 8601
  jackpot: number;
  /** Aktuell omsättning i kronor. */
  turnover?: number;
  /** Utlovad jackpot (0 om ingen). */
  jackpotAmount?: number;
  rowPrice?: number;
  matches: Match[];
}

/**
 * Typ-union för tillåtna spelnamn.
 */
export type GameType = 'stryktipset' | 'europatipset';
