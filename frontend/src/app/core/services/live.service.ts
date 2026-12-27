import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { NavigationEnd, Router } from '@angular/router';
import { Subscription, filter } from 'rxjs';
import { LiveCoupon, LiveMatch, TodoItem } from '../models/live.model';
import { ClockService } from './clock.service';
import { LocalStoreService } from './local-store.service';

const HIDDEN_KEY = 'poolspel.dolda';
const MAX_HIDDEN = 50;
/** Med en kupong igång hämtas ställningen varje minut, annars räcker det att titta till ibland. */
const LIVE_MS = 55_000;
const QUIET_MS = 5 * 60_000;
const BLINK_MS = 20_000;

/** Spelade kuponger under matcherna, och påminnelser. Hämtar bara när appen syns. */
@Injectable({ providedIn: 'root' })
export class LiveService {
  private readonly http = inject(HttpClient);
  private readonly store = inject(LocalStoreService);

  coupons: LiveCoupon[] = [];
  /** Sant när ett svar har kommit, så att en tom lista betyder att inget pågår. */
  loaded = false;
  loading = false;
  failed = false;
  /** Matcher där ställningen just ändrades: "spel-omgång-match". */
  readonly changed = new Set<string>();

  private all: TodoItem[] = [];
  private hidden: string[];
  private liveAt = 0;
  private todoAt = 0;
  private todoRequest?: Subscription;

  constructor() {
    const kept = this.store.read(HIDDEN_KEY);
    this.hidden = Array.isArray(kept) ? kept.filter((k): k is string => typeof k === 'string') : [];

    inject(ClockService).ticks.subscribe(returned => {
      if (document.visibilityState !== 'visible') return;
      const now = Date.now();
      if (returned || now - this.liveAt >= (this.running ? LIVE_MS : QUIET_MS)) this.load();
      if (returned || now - this.todoAt >= QUIET_MS) this.loadTodo();
    });
    // Det som gjordes på förra sidan kan ha bockat av en påminnelse eller startat en kupong
    inject(Router).events.pipe(filter(e => e instanceof NavigationEnd)).subscribe(() => this.refresh());
  }

  /** Efter något som kan ha bockat av en påminnelse eller startat en kupong. */
  refresh(): void {
    this.loadTodo();
    this.load();
  }

  /** Någon match återstår på en spelad kupong. */
  get running(): boolean {
    return this.coupons.some(c => c.finished < c.matches.length);
  }

  /** Högst tre påminnelser, det som brådskar först. */
  get todo(): TodoItem[] {
    return this.all.filter(t => !this.hidden.includes(t.key)).slice(0, 3);
  }

  hide(item: TodoItem): void {
    this.hideKey(item.key);
  }

  /** Raderna överst på alla sidor, utom de som användaren har tagit bort. */
  get bars(): LiveCoupon[] {
    return this.coupons.filter(c => !this.hidden.includes(this.barKey(c)));
  }

  /** Tar bort raden. Kupongen finns kvar i Mina system. */
  hideBar(c: LiveCoupon): void {
    this.hideKey(this.barKey(c));
  }

  private barKey(c: LiveCoupon): string {
    return `live-${c.systemId}`;
  }

  private hideKey(key: string): void {
    this.hidden = [...this.hidden.filter(k => k !== key), key].slice(-MAX_HIDDEN);
    this.store.write(HIDDEN_KEY, this.hidden);
  }

  load(): void {
    if (this.loading) return;
    this.loading = true;
    this.liveAt = Date.now();
    this.http.get<LiveCoupon[]>('/api/live').subscribe({
      next: coupons => {
        this.markChanges(coupons);
        // Det som pågår först, färdiga kuponger sist
        const done = (c: LiveCoupon) => Number(c.finished >= c.matches.length);
        this.coupons = [...coupons].sort((x, y) => done(x) - done(y));
        this.loading = false;
        this.loaded = true;
        this.failed = false;
      },
      error: () => {
        this.loading = false;
        this.failed = true;
      },
    });
  }

  key(c: LiveCoupon, m: LiveMatch): string {
    return `${c.game}-${c.drawNumber}-${m.eventNumber}`;
  }

  private loadTodo(): void {
    this.todoAt = Date.now();
    this.todoRequest?.unsubscribe();
    // En påminnelse är ingen felkälla att störa med: utan svar ligger de gamla kvar
    this.todoRequest = this.http.get<TodoItem[]>('/api/todo').subscribe({ next: t => (this.all = t), error: () => {} });
  }

  private markChanges(coupons: LiveCoupon[]): void {
    const goals = (m: LiveMatch) => (m.homeScore ?? 0) + (m.awayScore ?? 0);
    const before = new Map(this.coupons.flatMap(c => c.matches.map(m => [this.key(c, m), m] as const)));
    for (const c of coupons) {
      for (const m of c.matches) {
        const key = this.key(c, m);
        const old = before.get(key);
        if (!old || goals(old) === goals(m)) continue;
        this.changed.add(key);
        setTimeout(() => this.changed.delete(key), BLINK_MS);
      }
    }
  }
}
