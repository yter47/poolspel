export interface MatchAnalysis {
  eventNumber: number;
  homeTeam: string;
  awayTeam: string;
  publicDistribution: Probability;
  /** Slutlig sannolikhet: log-pool(marknad, modell) + Claudes begränsade justering. */
  statisticalProbability: Probability;
  /** Oddsen utan spelbolagets marginal (potensmetoden). null om odds saknas. */
  marketProbability: Probability | null;
  /** Dixon-Coles-modellen. null om statistik saknas. */
  poissonProbability: Probability | null;
  model: ModelDetails | null;
  /** Claudes justering i procentenheter (summa 0). null om Claude inte användes. */
  claudeAdjustment: Probability | null;
  /** Slutlig sannolikhet − folkets andel, i procentenheter. */
  valueEdge: ValueEdge;
  /** Slutlig sannolikhet / folkets andel. 1.0 = rättvist spelat. */
  valueRatio: ValueEdge;
  recommendation: '1' | 'X' | '2';
  valuePick: '1' | 'X' | '2';
  confidence: 'low' | 'medium' | 'high';
  reasoning: string;
  /** Matchen är struken och tecknet lottas. */
  drawnByLot?: boolean;
}

export interface ModelDetails {
  lambdaHome: number;
  lambdaAway: number;
  dataSource: string;
  sampleSize: number;
  overround: number | null;
}

export interface Probability {
  home: number;
  draw: number;
  away: number;
}

export interface ValueEdge {
  home: number;
  draw: number;
  away: number;
}

export type Sign = '1' | 'X' | '2';

/** Plockar ut värdet för ett tecken ur en 1/X/2-struktur. */
export function pick(p: { home: number; draw: number; away: number }, sign: string): number {
  return sign === '1' ? p.home : sign === 'X' ? p.draw : p.away;
}
