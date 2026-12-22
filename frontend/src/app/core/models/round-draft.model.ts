import { MatchAnalysis } from './analysis.model';
import { Draw, GameType } from './draw.model';
import { MatchSelection, SystemSuggestion } from './system.model';
import { ClaudeStatus } from '../services/analysis.service';

/** Omgången som ett sparat arbete hör till. */
export interface RoundRef {
  game: GameType;
  drawNumber: string;
  roundId: number;
  closeTime: string;
}

export interface KeptAnalysis {
  analyses: MatchAnalysis[];
  /** null när analysen kom med ett optimerat system, då servern inte berättar hur Claude-steget gick. */
  claudeStatus: ClaudeStatus | null;
  /** När svaret kom (ms). */
  at: number;
}

export interface DraftChoices {
  /** Matchnummer → låsta tecken, i ordningen 1, X, 2. */
  locks: Record<number, string[]>;
  maxRows: number;
  riskMode: 'auto' | 'manual';
  risk: number;
}

export interface KeptSystem {
  uid: string;
  round: RoundRef;
  suggestion: SystemSuggestion;
  analyses: MatchAnalysis[];
  at: number;
  /** Namnet användaren har skrivit men kanske inte sparat. */
  name: string;
  /** Låsningar och inställningar som systemet byggdes med. */
  basis: string;
}

export type PaidRequest = 'analysis' | 'system';

/** Allt pågående arbete för ett spel. Gäller bara omgången i `draw`. */
export interface GameDraft {
  draw: Draw | null;
  roundId: number | null;
  /** true när omgången kommer från telefonens minne och servern inte har kunnat bekräfta den. */
  unverified: boolean;
  checking: boolean;
  /** Satt när Svenska Spel inte har någon öppen omgång. */
  noDrawMessage: string | null;
  analysis: KeptAnalysis | null;
  choices: DraftChoices;
  system: KeptSystem | null;
  analyzing: boolean;
  optimizing: boolean;
  /** Ett anrop vars svar aldrig kom fram, t.ex. för att appen laddades om. */
  interrupted: PaidRequest | null;
  /** När servern senast väntas ha gjort en ny Claude-analys för omgången (ms). */
  claudeAt: number | null;
  /** Numret på en tidigare omgång vars utkast inte visas längre. */
  droppedRound: string | null;
}

/** Ett system som håller på att matas in hos Svenska Spel. */
export interface HandinRecord {
  uid: string;
  round: RoundRef;
  name: string;
  totalRows: number;
  costSek: number;
  selections: MatchSelection[];
  /** Följer med när ett osparat system sparas. */
  analysisJson?: string;
  /** Matchnummer som är avprickade. */
  ticked: number[];
  /** Antal matcher per steg. */
  size: number;
  /** Matchen som steget visar; 'end' = sista steget. */
  at: number | 'end';
  startedAt: number;
  /** När systemet markerades som spelat här. */
  playedAt: number | null;
}
