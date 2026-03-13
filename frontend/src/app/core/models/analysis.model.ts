export interface MatchAnalysis {
  eventNumber: number;
  homeTeam: string;
  awayTeam: string;
  publicDistribution: Probability;
  statisticalProbability: Probability;
  valueEdge: ValueEdge;
  recommendation: '1' | 'X' | '2';
  confidence: 'low' | 'medium' | 'high';
  reasoning: string;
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
