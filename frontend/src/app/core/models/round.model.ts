export interface Round {
  id: number;
  drawNumber: string;
  gameType: 'stryktipset' | 'europatipset';
  roundDate: string | null;  // ISO 8601
  status: 'open' | 'closed';
  createdAt: string;
}

export interface UpsertRoundRequest {
  drawNumber: string;
  gameType: string;
  roundDate: string | null;
}
