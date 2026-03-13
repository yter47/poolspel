import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';
import { SystemSuggestion } from '../models/system.model';
import { GameType } from '../models/draw.model';

@Injectable({ providedIn: 'root' })
export class SystemService {
  private readonly http = inject(HttpClient);

  optimizeSystem(game: GameType, maxRows: number): Observable<SystemSuggestion> {
    return this.http.post<SystemSuggestion>(`/api/system/${game}`, { maxRows });
  }
}
