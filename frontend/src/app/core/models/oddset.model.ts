export interface OddsetLeague {
  path: string;
  name: string;
  country: string;
  eventCount: number;
  popular: boolean;
  /** Antal kommande matcher (null = inte kontrollerat). */
  matchCount: number | null;
  /** Ligan täcks av börsoddsen (värdesökning mot Betfair/Pinnacle). */
  sharp?: boolean;
}

/** Claudes nyhetskoll av ett spel. Ändrar inte värdet, bara flaggar. */
export interface NewsVerdict {
  eventId: number;
  selectionId: string;
  verdict: 'ok' | 'warning' | 'avoid' | 'no-source' | 'unknown';
  reason: string;
  source: string | null;
  checkedAt: string;
}

export interface NewsCheckResult {
  verdicts: NewsVerdict[];
  claudeStatus: string;
  searches: number;
  costUsd: number | null;
}

/** Värdesökning över flera ligor och en tidsperiod. */
export interface OddsetScanResult {
  analyses: OddsetMatchAnalysis[];
  matchesInPeriod: number;
  matchesScanned: number;
  sharpRemaining: number | null;
}

export interface OddsetEvent {
  id: number;
  homeTeam: string;
  awayTeam: string;
  start: string;
  league: string;
  oddsHome: number | null;
  oddsDraw: number | null;
  oddsAway: number | null;
}

/** result = 1X2/dubbelchans, goals = målmarknader, dnb = pengarna tillbaka vid oavgjort, player = målskytt. */
export type SelectionKind = 'result' | 'goals' | 'dnb' | 'player' | 'corners' | 'cards' | 'shots';

/** Odds och värde hos ett bolag (nycklar i core/services/bookmaker.ts). */
export interface BookmakerPrice {
  bookmaker: string;
  odds: number;
  ev: number;
}

export interface OddsetSelection {
  id: string;
  market: string;
  label: string;
  kind: SelectionKind;
  odds: number;
  /** Oddsets bedömning utan marginal. */
  marketProbability: number;
  /** Dixon-Coles på statistik (null utan statistik). */
  modelProbability: number | null;
  /** Vår bedömning (marknad + modell). För dnb: chansen att inte förlora insatsen. */
  probability: number;
  /** Förväntad avkastning per krona (0,05 = +5 %). */
  ev: number;
  /** Skarp marknad (Betfair-börsen/Pinnacle) utan marginal, när den finns. Då är probability samma. */
  sharpProbability?: number | null;
  /** Utfallet hos den skarpa källan (null = källan har inte marknaden), sparas i dagboken. */
  sharpKey?: string | null;
  /** Odds där spelet varken går plus eller minus enligt källan, med källa och tid. */
  sharpFairOdds?: number | null;
  sharpSource?: string | null;
  sharpUpdated?: string | null;
  /** Alla bolag som har spelet, Oddset inräknat. */
  prices?: BookmakerPrice[] | null;
}

export interface OddsetPick {
  selection: OddsetSelection;
  source: 'claude' | 'model';
  probability: number;
  ev: number;
  confidence: 'high' | 'medium' | 'low';
  reasoning: string;
}

export interface OddsetMatchAnalysis {
  eventId: number;
  homeTeam: string;
  awayTeam: string;
  start: string;
  league: string;
  lambdaHome: number;
  lambdaAway: number;
  modelLambdaHome: number | null;
  modelLambdaAway: number | null;
  dataSource: string | null;
  candidates: OddsetSelection[];
  scorers: OddsetSelection[];
  pick: OddsetPick | null;
  /** Varifrån de skarpa oddsen kom, t.ex. "Betfair-börsen". null = inga för matchen. */
  sharpSource?: string | null;
  sharpUpdated?: string | null;
  /** Varför skarpa odds saknas för matchen. */
  sharpNote?: string | null;
  leaguePath?: string | null;
  englishHome?: string | null;
  englishAway?: string | null;
  /** Bolag som svarade men inte har matchen. */
  missingBookmakers?: string[] | null;
  /** Bolag som inte svarade: vi vet inte om de har spelen. */
  failedBookmakers?: string[] | null;
  /** Bolagsvalet som appens förslag (pick) bygger på. Sätts i klienten. */
  pickedFor?: string;
}

/** Ett valt spel på kupongen. */
export interface CouponLeg {
  eventId: number;
  match: string;
  selection: OddsetSelection;
  probability: number;
  ev: number;
  fromClaude: boolean;
  /** Valt bolag har inte spelet. Odds och värde gäller då inte. */
  missing?: boolean;
}
