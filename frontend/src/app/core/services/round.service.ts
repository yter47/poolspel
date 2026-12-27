import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';
import { Round, RoundMatch, UpsertRoundRequest } from '../models/round.model';

@Injectable({ providedIn: 'root' })
export class RoundService {
  private readonly http = inject(HttpClient);

  upsertRound(request: UpsertRoundRequest): Observable<Round> {
    return this.http.post<Round>('/api/rounds/upsert', request);
  }

  getRounds(game?: string): Observable<Round[]> {
    const params: Record<string, string> = game ? { game } : {};
    return this.http.get<Round[]>('/api/rounds', { params });
  }

  getMatches(roundId: number): Observable<RoundMatch[]> {
    return this.http.get<RoundMatch[]>(`/api/rounds/${roundId}/matches`);
  }
}
