export interface SystemSuggestion {
  selections: MatchSelection[];
  totalRows: number;
  expectedValue: number;
  summary: string;
}

export interface MatchSelection {
  eventNumber: number;
  homeTeam: string;
  awayTeam: string;
  selectedOutcomes: string[];
  isGardered: boolean;
  kellyValue: number;
}
