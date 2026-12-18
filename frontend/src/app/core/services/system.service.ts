import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';
import { OptimizationResult, MatchOverride } from '../models/system.model';
import { GameType } from '../models/draw.model';

@Injectable({ providedIn: 'root' })
export class SystemService {
  private readonly http = inject(HttpClient);

  /**
   * @param risk 0–1 (0 = värde/skrällar, 1 = säkrast). null = automatiskt (högst förväntad återbetalning).
   */
  optimizeSystem(
    game: GameType,
    maxRows: number,
    overriddenEvents: MatchOverride[] = [],
    risk: number | null = null,
  ): Observable<OptimizationResult> {
    return this.http.post<OptimizationResult>(`/api/system/${game}`, { maxRows, overriddenEvents, risk });
  }
}
