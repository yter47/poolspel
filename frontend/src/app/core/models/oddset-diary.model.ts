import { SelectionKind } from './oddset.model';

/** won/lost, void = ogiltigt spel, refund = insatsen tillbaka enligt spelets villkor (bara dnb). */
export type LegResult = 'won' | 'lost' | 'void' | 'refund';

/**
 * closing = pris högst 15 min före avspark, early = bara ett äldre pris, pending = inte startad,
 * manual = inskrivet för hand, inget att jämföra med,
 * missed = täcks av källan men inget pris hann hämtas, no-league/no-market = källan täcker det inte.
 */
export type ClosingStatus = 'closing' | 'early' | 'pending' | 'missed' | 'no-league' | 'no-market' | 'manual';

export interface DiaryLeg {
  id: number;
  eventId: number;
  homeTeam: string;
  awayTeam: string;
  league: string;
  start: string;
  market: string;
  label: string;
  kind: SelectionKind | 'manual';
  odds: number;
  /** null = spelet skrevs in för hand. */
  probability: number | null;
  /** Börsens rättvisa odds när kupongen sparades. */
  sharpFairOdds: number | null;
  sharpSource: string | null;
  sharpAt: string | null;
  newsVerdict: 'ok' | 'warning' | 'avoid' | null;
  newsReason: string | null;
  newsSource: string | null;
  newsCheckedAt: string | null;
  result: LegResult | null;
  canRefund: boolean;
  closingStatus: ClosingStatus;
  closingNote: string | null;
  closingFairOdds: number | null;
  closingSource: string | null;
  closingAt: string | null;
  closingMinutesBefore: number | null;
  /** Bara mot ett riktigt stängningspris. null = okänt. */
  clv: number | null;
  /** Mot ett tidigare pris. Ingår inte i snittet. */
  earlyClv: number | null;
}

/** Ett spel som skrivs in för hand. start är avspark i ISO-format. */
export interface ManualLeg {
  homeTeam: string;
  awayTeam: string;
  label: string;
  start: string;
  odds: number;
  result: LegResult | null;
}

export interface DiaryBet {
  id: number;
  bookmaker: string;
  placedAt: string;
  stakePerRow: number;
  sizes: number[];
  rows: number;
  totalStake: number;
  settled: boolean;
  undecidedRows: number;
  payoutSoFar: number;
  /** Insatsen på de rader som är avgjorda. */
  decidedStake: number;
  /** null tills alla rader är avgjorda. */
  payout: number | null;
  net: number | null;
  legs: DiaryLeg[];
}

export interface ClosingLineSummary {
  average: number | null;
  count: number;
  matches: number;
  beat: number;
  early: number;
  missed: number;
  notCovered: number;
  pending: number;
}

export interface OddsetDiary {
  bets: DiaryBet[];
  summary: {
    settledBets: number;
    stake: number;
    payout: number;
    net: number;
    openBets: number;
    openStake: number;
    closingLine: ClosingLineSummary;
  };
  budget: {
    configured: boolean;
    creditsThisMonth: number;
    monthlyMax: number;
    reserve: number;
    remaining: number | null;
  };
}
