import { MatchAnalysis, Probability, ValueEdge } from './analysis.model';

export type { MatchAnalysis, ValueEdge } from './analysis.model';
export type AnalysisProbability = Probability;

export interface SystemSuggestion {
  selections: MatchSelection[];
  totalRows: number;
  costSek: number;
  metrics: SystemMetrics;
  /** 0 = maximera värde (skrällar), 1 = maximera chansen till 13 rätt. */
  riskUsed: number;
  /** true = risknivån valdes automatiskt för högst förväntad återbetalning. */
  riskAuto: boolean;
  summary: string;
}

export interface SystemMetrics {
  p13: number;
  p12Plus: number;
  p11Plus: number;
  p10Plus: number;
  expectedBestCorrect: number;
  costSek: number;
  expectedReturnSek: number | null;
  expectedRoi: number | null;
  turnoverSek: number | null;
  simulations: number;
  expectedReturnByDivision: Record<string, number> | null;
  // Fälten nedan saknas i utkast som sparades innan de fanns
  /** Chansen att få tillbaka mer än insatsen. */
  profitChance?: number | null;
  /** Som expectedRoi men utan utdelningen för 13 rätt. */
  roiWithoutTop?: number | null;
  roiLow?: number | null;
  roiHigh?: number | null;
  currentTurnoverSek?: number | null;
  /** Pengar från förra omgången i 13-rättspotten. null = inte känt än. */
  rolloverSek?: number | null;
  /** Varför återbetalningen inte visas. */
  returnNote?: 'early' | 'no-history' | null;
  /** Matcher som saknas i omgången från Svenska Spel. */
  missingMatches?: number;
}

export interface MatchSelection {
  eventNumber: number;
  homeTeam: string;
  awayTeam: string;
  selectedOutcomes: string[];
  isGardered: boolean;
  isLocked: boolean;
  /** Sannolikheten att rätt tecken finns med. */
  coverageProbability: number;
  /** Snittlig värdekvot p/folket för valda tecken. */
  valueIndex: number;
}

export interface MatchOverride {
  eventNumber: number;
  outcomes: string[];
}

export interface OptimizationResult {
  suggestion: SystemSuggestion;
  analyses: MatchAnalysis[];
}
