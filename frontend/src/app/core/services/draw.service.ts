import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';
import { Draw, GameType } from '../models/draw.model';

/**
 * Tjänst för att hämta omgångsdata från PoolSpel-backend.
 * Backend proxyas via proxy.conf.json: /api/* → http://localhost:5000
 */
@Injectable({ providedIn: 'root' })
export class DrawService {
  private readonly http = inject(HttpClient);

  /**
   * Hämtar den aktuella öppna omgången för ett givet spel.
   */
  getCurrentDraw(game: GameType): Observable<Draw> {
    return this.http.get<Draw>(`/api/draws/${game}`);
  }

  /**
   * Hämtar alla tillgängliga omgångar för ett givet spel.
   */
  getAllDraws(game: GameType): Observable<Draw[]> {
    return this.http.get<Draw[]>(`/api/draws/${game}/all`);
  }
}
