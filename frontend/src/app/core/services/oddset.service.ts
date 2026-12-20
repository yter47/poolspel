import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable, map, of, tap } from 'rxjs';
import {
  CouponLeg, OddsetEvent, OddsetLeague, OddsetMatchAnalysis, OddsetSelection,
} from '../models/oddset.model';
import { ClaudeStatus } from './analysis.service';

export const MAX_ODDSET_EVENTS = 8;

export type BetType = 'result' | 'goals' | 'player' | 'corners' | 'cards' | 'shots';

export const BET_TYPES: { value: BetType; label: string; icon: string }[] = [
  { value: 'result', label: 'Resultat', icon: 'sports_score' },
  { value: 'goals', label: 'Mål', icon: 'sports_soccer' },
  { value: 'player', label: 'Målskyttar', icon: 'person' },
  { value: 'corners', label: 'Hörnor', icon: 'flag' },
  { value: 'cards', label: 'Kort', icon: 'style' },
  { value: 'shots', label: 'Skott på mål', icon: 'gps_fixed' },
];

/**
 * Oddset-API plus kupongens tillstånd. Tillståndet ligger här (inte i komponenten)
 * så att valda matcher och spel finns kvar när man byter flik.
 */
@Injectable({ providedIn: 'root' })
export class OddsetService {
  private readonly http = inject(HttpClient);

  private leaguesCache: OddsetLeague[] | null = null;

  /** Valda matcher, i den ordning de valdes. */
  readonly selected = new Map<number, OddsetEvent>();
  analyses: OddsetMatchAnalysis[] = [];
  /** Spelet per match (eventId → valt utfall). */
  readonly legs = new Map<number, CouponLeg>();
  claudeStatus: ClaudeStatus | null = null;
  /** Anrop kvar denna månad hos odds-API:t för börsoddsen (null = okänt). */
  sharpRemaining: number | null = null;
  activeLeague: string | null = null;
  sizes = new Set<number>();
  /** Speltyper appen får välja bland. */
  betTypes = new Set<BetType>(BET_TYPES.map(t => t.value));
  /** Speltyperna i senaste analysen (för att se om den behöver göras om). */
  analyzedBetTypes = '';
  stake = 10;

  getLeagues(): Observable<OddsetLeague[]> {
    if (this.leaguesCache) return of(this.leaguesCache);
    return this.http.get<OddsetLeague[]>('/api/oddset/leagues').pipe(tap(l => (this.leaguesCache = l)));
  }

  getEvents(path: string): Observable<OddsetEvent[]> {
    return this.http.get<OddsetEvent[]>('/api/oddset/events', { params: { path } });
  }

  get betTypesKey(): string {
    return [...this.betTypes].sort().join('+');
  }

  /** useClaude = false: bara modellen räknar (gratis), t.ex. för att söka spel med positivt värde. */
  analyze(eventIds: number[], useClaude = true): Observable<{ analyses: OddsetMatchAnalysis[]; claudeStatus: ClaudeStatus }> {
    const betTypes = [...this.betTypes];
    return this.http
      .post<OddsetMatchAnalysis[]>('/api/oddset/analyze', { eventIds, includeStats: true, betTypes, useClaude },
        { observe: 'response' })
      .pipe(map(res => {
        const left = res.headers.get('X-Sharp-Remaining');
        if (left !== null) this.sharpRemaining = Number(left);
        return res;
      }), map(res => ({
        analyses: res.body ?? [],
        claudeStatus: (res.headers.get('X-Claude-Status') ?? 'ok') as ClaudeStatus,
      })));
  }

  /** Lägger in analysens val på kupongen och väljer kombinationen av alla matcher som spelform. */
  applyAnalysis(analyses: OddsetMatchAnalysis[], claudeStatus: ClaudeStatus): void {
    this.analyses = analyses;
    this.claudeStatus = claudeStatus;
    this.analyzedBetTypes = this.betTypesKey;
    this.legs.clear();
    for (const a of analyses) {
      if (!a.pick) continue;
      this.legs.set(a.eventId, {
        eventId: a.eventId,
        match: `${a.homeTeam} – ${a.awayTeam}`,
        selection: a.pick.selection,
        probability: a.pick.probability,
        ev: a.pick.ev,
        fromClaude: a.pick.source === 'claude',
      });
    }
    this.sizes = new Set([Math.max(1, this.legs.size)]);
  }

  /** Byter spel i en match. Claudes bedömning gäller bara Claudes eget val. */
  choose(a: OddsetMatchAnalysis, s: OddsetSelection): void {
    const isPick = a.pick?.selection.id === s.id;
    this.legs.set(a.eventId, {
      eventId: a.eventId,
      match: `${a.homeTeam} – ${a.awayTeam}`,
      selection: s,
      probability: isPick ? a.pick!.probability : s.probability,
      ev: isPick ? a.pick!.ev : s.ev,
      fromClaude: isPick && a.pick!.source === 'claude',
    });
  }

  remove(eventId: number): void {
    this.selected.delete(eventId);
    this.legs.delete(eventId);
    this.analyses = this.analyses.filter(a => a.eventId !== eventId);
    const n = this.legs.size;
    this.sizes = new Set([...this.sizes].filter(k => k <= n));
    if (this.sizes.size === 0 && n > 0) this.sizes.add(n);
  }

  clear(): void {
    this.selected.clear();
    this.legs.clear();
    this.analyses = [];
    this.claudeStatus = null;
    this.sizes = new Set();
  }
}
