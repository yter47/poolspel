import { Injectable, inject, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable, tap, switchMap, of } from 'rxjs';
import { Draw, GameType } from '../models/draw.model';
import { RoundService } from './round.service';

@Injectable({ providedIn: 'root' })
export class DrawService {
  private readonly http = inject(HttpClient);
  private readonly roundService = inject(RoundService);

  // Holds the DB round ID for the currently loaded draw per game
  readonly currentRoundId = signal<Record<GameType, number | null>>({
    stryktipset: null,
    europatipset: null,
  });

  getCurrentDraw(game: GameType): Observable<Draw> {
    return this.http.get<Draw>(`/api/draws/${game}`).pipe(
      switchMap(draw => {
        // Upsert round to DB silently, expose the round ID
        return this.roundService.upsertRound({
          drawNumber: draw.drawNumber,
          gameType: game,
          roundDate: draw.closeTime,
        }).pipe(
          tap(round => {
            this.currentRoundId.update(ids => ({ ...ids, [game]: round.id }));
          }),
          switchMap(() => of(draw))
        );
      })
    );
  }

  getAllDraws(game: GameType): Observable<Draw[]> {
    return this.http.get<Draw[]>(`/api/draws/${game}/all`);
  }
}
