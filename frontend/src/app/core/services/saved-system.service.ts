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

  getOverview(game?: string): Observable<OverviewResponse> {
    const params: Record<string, string> = game ? { game } : {};
    return this.http.get<OverviewResponse>('/api/saved-systems/overview', { params });
  }

  getAccuracy(game?: string): Observable<AccuracyStats> {
    const params: Record<string, string> = game ? { game } : {};
    return this.http.get<AccuracyStats>('/api/saved-systems/accuracy', { params });
  }
}
