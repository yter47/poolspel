import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable, map, of, tap } from 'rxjs';
import {
  CouponLeg, NewsCheckResult, NewsVerdict, OddsetEvent, OddsetLeague, OddsetMatchAnalysis, OddsetScanResult,
  OddsetSelection,
} from '../models/oddset.model';
import { ClaudeStatus } from './analysis.service';
import { BOOKMAKERS, BookmakerChoice, analysisAt, priced } from './bookmaker';

const BOOKMAKER_KEY = 'poolspel.bookmaker';

export const MAX_ODDSET_EVENTS = 8;

/** Ligorna som värdesökningen börjar med. */
export const TOP_FIVE_LEAGUES = [
  'england/premier_league', 'spain/la_liga', 'italy/serie_a', 'germany/bundesliga', 'france/ligue_1',
];

export type ScanPeriod = 'today' | 'tomorrow' | '3d' | '7d' | 'custom';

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

  /** Senaste värdesökningen (sparas när man byter flik). */
  scan: OddsetScanResult | null = null;
  scanPaths = new Set<string>(TOP_FIVE_LEAGUES);
  scanPeriod: ScanPeriod = 'today';
  scanFrom = '';
  scanTo = '';
  /** Claudes nyhetskoll per spel (nyckel: eventId|selectionId). */
  readonly news = new Map<string, NewsVerdict>();
  lastNewsCheck: NewsCheckResult | null = null;
  activeLeague: string | null = null;
  sizes = new Set<number>();
  /** Speltyper appen får välja bland. */
  betTypes = new Set<BetType>(BET_TYPES.map(t => t.value));
  /** Speltyperna i senaste analysen (för att se om den behöver göras om). */
  analyzedBetTypes = '';
  stake = 10;

  private chosenBookmaker: BookmakerChoice = this.storedBookmaker();
  private views = new WeakMap<OddsetMatchAnalysis, OddsetMatchAnalysis>();

  /** Bolaget vars odds visas och räknas med. "best" = högst odds per spel. */
  get bookmaker(): BookmakerChoice {
    return this.chosenBookmaker;
  }

  set bookmaker(value: BookmakerChoice) {
    this.chosenBookmaker = value;
    this.views = new WeakMap();
    try { localStorage.setItem(BOOKMAKER_KEY, value); } catch { /* valet gäller ändå till appen stängs */ }
  }

  private storedBookmaker(): BookmakerChoice {
    try {
      const v = localStorage.getItem(BOOKMAKER_KEY);
      return v && BOOKMAKERS.some(b => b.key === v) ? v : 'best';
    } catch {
      return 'best';
    }
  }

  /** Analysen med valt bolags odds och värde. */
  view(a: OddsetMatchAnalysis): OddsetMatchAnalysis {
    let v = this.views.get(a);
    if (!v) this.views.set(a, (v = analysisAt(a, this.chosenBookmaker)));
    return v;
  }

  /** Kupongens spel med ett visst bolags odds. */
  legAt(leg: CouponLeg, choice: BookmakerChoice): CouponLeg {
    const s = priced(leg.selection, choice);
    if (!s) return { ...leg, missing: true };
    // Claudes egen chans räknas om med bolagets odds. Vid "pengarna tillbaka" används alltid vår bedömning.
    const ev = leg.fromClaude && s.kind !== 'dnb' ? leg.probability * s.odds - 1 : s.ev;
    return { ...leg, selection: s, ev, missing: false };
  }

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
    const pickedFor = this.bookmaker;
    return this.http
      .post<OddsetMatchAnalysis[]>('/api/oddset/analyze', { eventIds, includeStats: true, betTypes, useClaude, bookmaker: pickedFor },
        { observe: 'response' })
      .pipe(map(res => {
        const left = res.headers.get('X-Sharp-Remaining');
        if (left !== null) this.sharpRemaining = Number(left);
        return res;
      }), map(res => ({
        analyses: (res.body ?? []).map(a => ({ ...a, pickedFor })),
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

  /** Värde i alla matcher i ligorna som startar inom perioden. Kostar 2 anrop per liga hos odds-API:t. */
  runScan(paths: string[], from: Date, to: Date): Observable<OddsetScanResult> {
    return this.http
      .post<OddsetScanResult>('/api/oddset/scan', { paths, from: from.toISOString(), to: to.toISOString() })
      .pipe(map(r => ({ ...r, analyses: r.analyses.map(a => ({ ...a, pickedFor: 'best' })) })), tap(r => {
        this.scan = r;
        if (r.sharpRemaining !== null) this.sharpRemaining = r.sharpRemaining;
      }));
  }

  newsFor(eventId: number, selectionId: string): NewsVerdict | undefined {
    return this.news.get(`${eventId}|${selectionId}`);
  }

  /** Nyhetskoll med Claude och webbsökning (kostar Claude-krediter, högst 10 spel). */
  checkNews(bets: { analysis: OddsetMatchAnalysis; selection: OddsetSelection }[]): Observable<NewsCheckResult> {
    const body = {
      bets: bets.map(({ analysis: a, selection: s }) => ({
        eventId: a.eventId, selectionId: s.id, homeTeam: a.homeTeam, awayTeam: a.awayTeam, league: a.league,
        start: a.start, market: s.market, label: s.label, odds: s.odds, probability: s.probability,
        sharpProbability: s.sharpProbability ?? null, ev: s.ev,
      })),
    };
    return this.http.post<NewsCheckResult>('/api/oddset/news-check', body).pipe(tap(r => {
      this.lastNewsCheck = r;
      for (const v of r.verdicts) this.news.set(`${v.eventId}|${v.selectionId}`, v);
    }));
  }

  /**
   * Lägger ett spel från värdesökningen på kupongen. Matchen läggs till bland de valda.
   * Returnerar false om kupongen redan är full.
   */
  addFromScan(a: OddsetMatchAnalysis, s: OddsetSelection): boolean {
    if (!this.selected.has(a.eventId)) {
      if (this.selected.size >= MAX_ODDSET_EVENTS) return false;
      const full = (label: string) =>
        a.candidates.find(c => c.market === 'Fulltid' && c.label.startsWith(label))?.odds ?? null;
      this.selected.set(a.eventId, {
        id: a.eventId, homeTeam: a.homeTeam, awayTeam: a.awayTeam, start: a.start, league: a.league,
        oddsHome: full('1 '), oddsDraw: full('X '), oddsAway: full('2 '),
      });
    }
    if (!this.analyses.some(x => x.eventId === a.eventId)) {
      this.analyses = [...this.analyses, a];
      this.analyzedBetTypes = this.betTypesKey;
    }
    this.choose(a, s);
    if (this.sizes.size === 0) this.sizes = new Set([this.legs.size]);
    return true;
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
