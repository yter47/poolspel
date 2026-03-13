import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';
import { MatchAnalysis } from '../models/analysis.model';
import { GameType } from '../models/draw.model';

@Injectable({ providedIn: 'root' })
export class AnalysisService {
  private readonly http = inject(HttpClient);

  analyzeDrawWithStats(game: GameType): Observable<MatchAnalysis[]> {
    return this.http.post<MatchAnalysis[]>(`/api/analysis/${game}`, { includeStats: true });
  }

  analyzeDrawWithoutStats(game: GameType): Observable<MatchAnalysis[]> {
    return this.http.post<MatchAnalysis[]>(`/api/analysis/${game}`, { includeStats: false });
  }
}
