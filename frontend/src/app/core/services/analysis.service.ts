import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable, map } from 'rxjs';
import { MatchAnalysis } from '../models/analysis.model';
import { GameType } from '../models/draw.model';

/** Hur Claude-steget gick (headern X-Claude-Status från backend). */
export type ClaudeStatus = 'ok' | 'off' | 'no-credits' | 'auth' | 'refused' | 'error';

export interface AnalysisResult {
  analyses: MatchAnalysis[];
  claudeStatus: ClaudeStatus;
}

@Injectable({ providedIn: 'root' })
export class AnalysisService {
  private readonly http = inject(HttpClient);

  analyzeDrawWithStats(game: GameType): Observable<AnalysisResult> {
    return this.analyze(game, true);
  }

  analyzeDrawWithoutStats(game: GameType): Observable<AnalysisResult> {
    return this.analyze(game, false);
  }

  private analyze(game: GameType, includeStats: boolean): Observable<AnalysisResult> {
    return this.http
      .post<MatchAnalysis[]>(`/api/analysis/${game}`, { includeStats }, { observe: 'response' })
      .pipe(map(res => ({
        analyses: res.body ?? [],
        claudeStatus: (res.headers.get('X-Claude-Status') ?? 'ok') as ClaudeStatus,
      })));
  }
}
