import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';
import { SaveSystemRequest, SavedSystem, OverviewResponse, AccuracyStats } from '../models/saved-system.model';

@Injectable({ providedIn: 'root' })
export class SavedSystemService {
  private readonly http = inject(HttpClient);

  saveSystem(request: SaveSystemRequest): Observable<SavedSystem> {
    return this.http.post<SavedSystem>('/api/saved-systems', request);
  }

  /** Ett system som lämnades in utan att sparas. Det blir markerat som spelat. */
  saveManual(roundId: number, selections: { eventNumber: number; selectedOutcomes: string[] }[]): Observable<SavedSystem> {
    return this.http.post<SavedSystem>('/api/saved-systems/manual', { roundId, selections });
  }

  getOverview(game?: string): Observable<OverviewResponse> {
    const params: Record<string, string> = game ? { game } : {};
    return this.http.get<OverviewResponse>('/api/saved-systems/overview', { params });
  }

  setPlayed(id: number, played: boolean): Observable<void> {
    return this.http.patch<void>(`/api/saved-systems/${id}/played`, { played });
  }

  getAccuracy(game?: string): Observable<AccuracyStats> {
    const params: Record<string, string> = game ? { game } : {};
    return this.http.get<AccuracyStats>('/api/saved-systems/accuracy', { params });
  }
}
