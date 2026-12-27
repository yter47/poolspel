export interface Round {
  id: number;
  drawNumber: string;
  gameType: 'stryktipset' | 'europatipset';
  roundDate: string | null;  // ISO 8601
  status: 'open' | 'closed';
  createdAt: string;
}

/** Lagen i en match, utan odds. Finns kvar även efter spelstopp. */
export interface RoundMatch {
  eventNumber: number;
  homeTeam: string;
  awayTeam: string;
}

export interface UpsertRoundRequest {
  drawNumber: string;
  gameType: string;
  roundDate: string | null;
}
