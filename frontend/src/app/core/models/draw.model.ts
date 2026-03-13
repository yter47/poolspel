import { Match } from './match.model';

/**
 * Representerar en omgång (draw) i Stryktipset eller Europatipset.
 */
export interface Draw {
  drawNumber: string;
  game: string;
  closeTime: string; // ISO 8601
  jackpot: number;
  matches: Match[];
}

/**
 * Typ-union för tillåtna spelnamn.
 */
export type GameType = 'stryktipset' | 'europatipset';
