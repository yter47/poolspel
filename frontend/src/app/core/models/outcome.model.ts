export interface Outcome {
  id: number;
  roundId: number;
  correctSigns: string[];
  prizeDistribution: PrizeDivision[];
  fetchedAt: string;
}

export interface PrizeDivision {
  name: string;
  numberOfWinners: number;
  winAmount: number;
}
