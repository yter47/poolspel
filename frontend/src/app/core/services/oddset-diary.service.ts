import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';
import { CouponLeg, NewsVerdict, OddsetMatchAnalysis } from '../models/oddset.model';
import { DiaryBet, LegResult, ManualLeg, OddsetDiary } from '../models/oddset-diary.model';

/** Ett spel på kupongen med det som ska sparas från analysen. */
export interface LegToSave {
  leg: CouponLeg;
  analysis: OddsetMatchAnalysis;
  /** Oddset som faktiskt togs. */
  odds: number;
  news?: NewsVerdict;
}

/** "1,95" eller "1.95" → 1.95. null om det inte är ett tal. */
export function parseDecimal(value: string | number | null | undefined): number | null {
  const text = String(value ?? '').trim().replace(/\s/g, '').replace(',', '.');
  return /^\d+(\.\d+)?$/.test(text) ? Number(text) : null;
}

/** Slumpad nyckel. crypto.randomUUID finns inte när mobilen använder appen över http i hemnätverket. */
export function newClientKey(): string {
  return Array.from(crypto.getRandomValues(new Uint8Array(16)), b => b.toString(16).padStart(2, '0')).join('');
}

@Injectable({ providedIn: 'root' })
export class OddsetDiaryService {
  private readonly http = inject(HttpClient);
  private readonly url = '/api/oddset/bets';

  /** Kupongen som sparades senast, så att den inte sparas två gånger av misstag. */
  savedSignature: string | null = null;

  get(): Observable<OddsetDiary> {
    return this.http.get<OddsetDiary>(this.url);
  }

  /** Samma clientKey igen ger ingen dubblett, så ett misslyckat anrop kan skickas om. */
  save(clientKey: string, bookmaker: string, stakePerRow: number, sizes: number[], legs: LegToSave[]): Observable<DiaryBet> {
    return this.http.post<DiaryBet>(this.url, {
      clientKey,
      bookmaker,
      stakePerRow,
      sizes,
      legs: legs.map(({ leg, analysis: a, odds, news }) => {
        const s = leg.selection;
        return {
          eventId: a.eventId, selectionId: s.id, homeTeam: a.homeTeam, awayTeam: a.awayTeam, league: a.league,
          start: a.start, market: s.market, label: s.label, kind: s.kind, odds, probability: leg.probability,
          leaguePath: a.leaguePath, englishHome: a.englishHome, englishAway: a.englishAway,
          sharpKey: s.sharpKey, sharpFairOdds: s.sharpFairOdds, sharpSource: s.sharpSource, sharpAt: s.sharpUpdated,
          newsVerdict: news?.verdict, newsReason: news?.reason, newsSource: news?.source, newsCheckedAt: news?.checkedAt,
        };
      }),
    });
  }

  /** Kupong som skrivs in för hand, även efter att matchen har spelats. */
  saveManual(clientKey: string, bookmaker: string, stakePerRow: number, sizes: number[], legs: ManualLeg[]): Observable<DiaryBet> {
    return this.http.post<DiaryBet>(`${this.url}/manual`, { clientKey, bookmaker, stakePerRow, sizes, legs });
  }

  update(
    id: number, bookmaker: string, stakePerRow: number, sizes: number[], legs: { id: number; odds: number }[],
  ): Observable<DiaryBet> {
    return this.http.put<DiaryBet>(`${this.url}/${id}`, { bookmaker, stakePerRow, sizes, legs });
  }

  setResult(betId: number, legId: number, result: LegResult | null): Observable<DiaryBet> {
    return this.http.put<DiaryBet>(`${this.url}/${betId}/results`, { results: [{ legId, result }] });
  }

  delete(id: number): Observable<void> {
    return this.http.delete<void>(`${this.url}/${id}`);
  }
}
