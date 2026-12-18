import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';
import { Outcome } from '../models/outcome.model';

@Injectable({ providedIn: 'root' })
export class OutcomeService {
  private readonly http = inject(HttpClient);

  fetchOutcome(roundId: number): Observable<Outcome> {
    return this.http.post<Outcome>(`/api/outcomes/${roundId}/fetch`, {});
  }

  getOutcome(roundId: number): Observable<Outcome> {
    return this.http.get<Outcome>(`/api/outcomes/${roundId}`);
  }

  patchEventOutcome(roundId: number, eventNumber: number, sign: string): Observable<Outcome> {
    return this.http.patch<Outcome>(`/api/outcomes/${roundId}/events/${eventNumber}`, { sign });
  }
}
