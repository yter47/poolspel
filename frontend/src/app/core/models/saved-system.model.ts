import { MatchSelection } from './system.model';

export interface SaveSystemRequest {
  roundId: number;
  name: string;
  totalRows: number;
  costSek: number;
  selections: MatchSelection[];
  analysisJson?: string;  // JSON-serialized MatchAnalysis[]
}

export interface SavedSystem {
  id: number;
  roundId: number;
  name: string;
  totalRows: number;
  costSek: number;
  createdAt: string;
  result: SystemResult | null;
}

export interface SystemResult {
  id: number;
  correctCount: number;
  bestRowIndex: number;
  rowResults: RowResult[];
  calculatedAt: string;
}

export interface RowResult {
  rowIndex: number;
  outcomes: string[];
  correctCount: number;
}

export interface SystemOverview {
  id: number;
  name: string;
  totalRows: number;
  costSek: number;
  createdAt: string;
  round: {
    id: number;
    drawNumber: string;
    gameType: string;
    roundDate: string | null;
    status: string;
    createdAt: string;
  };
  result: SystemResult | null;
  /** Tecknen per match som systemet sparades med. */
  selections: MatchSelection[];
  /** Användaren har markerat att systemet lämnades in. */
  isPlayed: boolean;
  /** Utdelning i kronor. null = inte avgjort eller okända belopp, 0 = ingen utdelning. */
  payoutSek: number | null;
  /** Utdelning minus insats. null när utdelningen är okänd. */
  netSek: number | null;
}

export interface OverviewStats {
  bestCorrectCount: number;
  averageCorrectCount: number;
  totalSpentSek: number;
  totalSystems: number;
  playedSystems: number;
  /** Spelade system med känd utdelning. */
  settledPlayedSystems: number;
  /** Insats för alla spelade system, även oavgjorda. */
  playedCostSek: number;
  /** Insats för spelade system med känd utdelning. */
  settledCostSek: number;
  payoutSek: number;
  /** payoutSek − settledCostSek */
  netSek: number;
}

export interface OverviewResponse {
  systems: SystemOverview[];
  stats: OverviewStats;
}

export interface AccuracyStats {
  totalRoundsWithResults: number;
  totalMatchesAnalyzed: number;
  overallAccuracy: number;
  highConfidenceAccuracy: number;
  positiveEdgeAccuracy: number;
  byOutcome: Record<string, OutcomeAccuracy>;
  /** Nycklar: final, market, poisson, public. Lägre = bättre. */
  sourceScores: Record<string, SourceScore>;
  calibration: CalibrationBucket[];
  weightFit: WeightFit | null;
  valueBacktest: ValueBacktest | null;
}

export interface SourceScore {
  count: number;
  rps: number;
  logLoss: number;
  brier: number;
}

export interface CalibrationBucket {
  from: number;
  to: number;
  count: number;
  avgPredicted: number;
  observedFrequency: number;
}

export interface WeightFit {
  count: number;
  bestPoissonWeight: number;
  bestRps: number;
  currentPoissonWeight: number;
  currentRps: number;
}

export interface ValueBacktest {
  picks: number;
  hits: number;
  hitRate: number;
  avgPublicShare: number;
  avgPayoutIndex: number;
}

export interface OutcomeAccuracy {
  recommended: number;
  correct: number;
  accuracy: number;
}
