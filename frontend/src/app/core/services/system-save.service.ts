import { Injectable, inject } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { Observable, defer, finalize, map, of, shareReplay, switchMap, tap } from 'rxjs';
import { SaveSystemRequest, SystemOverview } from '../models/saved-system.model';
import { MatchSelection } from '../models/system.model';
import { RoundRef } from '../models/round-draft.model';
import { LocalStoreService } from './local-store.service';
import { SavedSystemService } from './saved-system.service';

const KEY = 'poolspel.sparade';
const MAX_ENTRIES = 20;

interface SaveEntry {
  uid: string;
  /** null = ett sparförsök gjordes men svaret kom aldrig. */
  id: number | null;
  name: string;
}

/**
 * Sparar ett byggt system exakt en gång, oavsett om det görs från System eller från inlämningen.
 * Kommer svaret aldrig fram (appen stängdes, nätet bröts) letas systemet upp hos servern
 * innan det sparas igen, så att det inte blir dubbletter.
 */
@Injectable({ providedIn: 'root' })
export class SystemSaveService {
  private readonly store = inject(LocalStoreService);
  private readonly api = inject(SavedSystemService);

  private entries: SaveEntry[] = this.load();
  private readonly running = new Map<string, Observable<number>>();

  savedId(uid: string): number | null {
    return this.entries.find(e => e.uid === uid)?.id ?? null;
  }

  /** Namnet systemet sparades med. */
  savedName(uid: string): string | null {
    const entry = this.entries.find(e => e.uid === uid);
    return entry?.id ? entry.name : null;
  }

  isSaving(uid: string): boolean {
    return this.running.has(uid);
  }

  save(uid: string, round: RoundRef, request: SaveSystemRequest): Observable<number> {
    const id = this.savedId(uid);
    if (id !== null) return of(id);
    const current = this.running.get(uid);
    if (current) return current;

    const run = defer(() => {
      const unanswered = this.entries.some(e => e.uid === uid);
      return unanswered ? this.findExisting(round, request) : of(null);
    }).pipe(
      switchMap(existing => {
        if (existing) return of({ id: existing.id, name: existing.name });
        this.put({ uid, id: null, name: request.name });
        return this.api.saveSystem(request).pipe(map(s => ({ id: s.id, name: request.name })));
      }),
      tap({
        next: s => this.put({ uid, id: s.id, name: s.name }),
        error: (err: unknown) => {
          // Servern svarade nej: inget sparades. Utan svar vet vi inte, så då behålls anteckningen.
          if (err instanceof HttpErrorResponse && err.status >= 400 && err.status < 500) this.drop(uid);
        },
      }),
      map(s => s.id),
      finalize(() => this.running.delete(uid)),
      shareReplay(1),
    );
    this.running.set(uid, run);
    return run;
  }

  private findExisting(round: RoundRef, request: SaveSystemRequest): Observable<SystemOverview | null> {
    const signs = (list: MatchSelection[]) =>
      list.map(s => `${s.eventNumber}:${[...s.selectedOutcomes].sort().join('')}`).join(' ');
    const wanted = signs(request.selections);
    // Namnet jämförs inte: det kan ha ändrats sedan det första försöket.
    return this.api.getOverview(round.game).pipe(map(o => o.systems.find(s =>
      s.round.id === request.roundId && s.totalRows === request.totalRows && signs(s.selections) === wanted) ?? null));
  }

  private put(entry: SaveEntry): void {
    this.entries = [...this.entries.filter(e => e.uid !== entry.uid), entry].slice(-MAX_ENTRIES);
    this.store.write(KEY, this.entries);
  }

  private drop(uid: string): void {
    this.entries = this.entries.filter(e => e.uid !== uid);
    this.store.write(KEY, this.entries);
  }

  private load(): SaveEntry[] {
    const raw = this.store.read(KEY);
    if (!Array.isArray(raw)) return [];
    return raw.filter((e): e is SaveEntry =>
      typeof e?.uid === 'string' && typeof e.name === 'string' && (e.id === null || typeof e.id === 'number'));
  }
}
