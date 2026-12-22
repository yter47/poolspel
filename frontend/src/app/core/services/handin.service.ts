import { Injectable, inject } from '@angular/core';
import { Observable, map, switchMap, tap } from 'rxjs';
import { HandinRecord, KeptSystem, RoundRef } from '../models/round-draft.model';
import { SystemOverview } from '../models/saved-system.model';
import { GameType } from '../models/draw.model';
import { LocalStoreService } from './local-store.service';
import { analysisJsonOf } from './round-draft.service';
import { SavedSystemService } from './saved-system.service';
import { SystemSaveService } from './system-save.service';

const KEY = 'poolspel.inlamning';
const SAVED_PREFIX = 'sparat-';
/** En påbörjad inmatning ligger kvar en tid efter spelstopp, så att den hinner markeras som spelad. */
const KEEP_AFTER_CLOSE_MS = 2 * 24 * 60 * 60_000;
export const CLOSING_SOON_MS = 60 * 60_000;

/**
 * Inmatning av ett system hos Svenska Spel, match för match. Varje avprickning sparas direkt,
 * eftersom telefonen kan stänga PoolSpel när man byter till Svenska Spels app.
 * Systemet kopieras hit, så en ny optimering eller en ny omgång ändrar aldrig en påbörjad kupong.
 */
@Injectable({ providedIn: 'root' })
export class HandinService {
  private readonly store = inject(LocalStoreService);
  private readonly api = inject(SavedSystemService);
  private readonly saves = inject(SystemSaveService);

  private records: HandinRecord[] = this.load();

  /** Påbörjade inmatningar som inte är markerade som spelade, senaste först. */
  get active(): HandinRecord[] {
    return this.records.filter(r => r.playedAt === null).sort((a, b) => b.startedAt - a.startedAt);
  }

  find(uid: string): HandinRecord | undefined {
    return this.records.find(r => r.uid === uid);
  }

  savedUid(systemId: number): string {
    return SAVED_PREFIX + systemId;
  }

  /** Inmatningen för ett sparat system, även om den började innan systemet sparades. */
  findSaved(systemId: number): HandinRecord | undefined {
    return this.records.find(r => this.savedIdOf(r) === systemId);
  }

  savedIdOf(record: HandinRecord): number | null {
    return record.uid.startsWith(SAVED_PREFIX)
      ? Number(record.uid.slice(SAVED_PREFIX.length))
      : this.saves.savedId(record.uid);
  }

  /** Inmatningen för det byggda systemet, även om den startades från Mina system. */
  findDraft(system: KeptSystem): HandinRecord | undefined {
    const savedId = this.saves.savedId(system.uid);
    return this.find(system.uid) ?? (savedId !== null ? this.findSaved(savedId) : undefined);
  }

  /** Börjar, eller fortsätter, med det byggda systemet. Ger nyckeln till sidan. */
  startDraft(system: KeptSystem, closeTime: string): string {
    const existing = this.findDraft(system);
    if (existing) return existing.uid;
    const s = system.suggestion;
    this.add({
      uid: system.uid,
      round: { ...system.round, closeTime },
      name: this.saves.savedName(system.uid) ?? system.name.trim(),
      totalRows: s.totalRows,
      costSek: s.costSek,
      selections: s.selections,
      analysisJson: analysisJsonOf(system),
    });
    return system.uid;
  }

  startSaved(system: SystemOverview): string {
    const existing = this.findSaved(system.id);
    if (existing) return existing.uid;
    const uid = this.savedUid(system.id);
    this.add({
      uid,
      round: {
        game: system.round.gameType as GameType,
        drawNumber: system.round.drawNumber,
        roundId: system.round.id,
        closeTime: system.round.roundDate ?? '',
      },
      name: system.name,
      totalRows: system.totalRows,
      costSek: system.costSek,
      selections: system.selections,
    });
    return uid;
  }

  update(uid: string, change: Partial<HandinRecord>): void {
    this.records = this.records.map(r => (r.uid === uid ? { ...r, ...change } : r));
    this.persist();
  }

  remove(uid: string): void {
    this.records = this.records.filter(r => r.uid !== uid);
    this.persist();
  }

  /** Spelad-markeringen ändrades i Mina system. */
  playedChanged(systemId: number, played: boolean): void {
    const record = this.findSaved(systemId);
    if (!record) return;
    if (played) this.update(record.uid, { playedAt: Date.now() });
    else this.remove(record.uid);
  }

  /** Sparar systemet om det behövs och markerar det sedan som spelat. Går att upprepa utan dubbletter. */
  markPlayed(uid: string, name: string): Observable<number> {
    const record = this.find(uid)!;
    const known = this.savedIdOf(record);
    const id$ = known !== null
      ? this.api.setPlayed(known, true).pipe(map(() => known))
      : this.saves.save(uid, record.round, {
          roundId: record.round.roundId,
          name,
          totalRows: record.totalRows,
          costSek: record.costSek,
          selections: record.selections,
          analysisJson: record.analysisJson,
        }).pipe(switchMap(id => this.api.setPlayed(id, true).pipe(map(() => id))));
    return id$.pipe(tap(() => this.update(uid, { playedAt: Date.now(), analysisJson: undefined })));
  }

  private add(base: Pick<HandinRecord, 'uid' | 'round' | 'name' | 'totalRows' | 'costSek' | 'selections' | 'analysisJson'>): void {
    const record: HandinRecord = {
      ...base,
      ticked: [],
      size: 3,
      at: base.selections[0]?.eventNumber ?? 'end',
      startedAt: Date.now(),
      playedAt: null,
    };
    this.records = [...this.records, record];
    this.persist();
  }

  private persist(): void {
    this.store.write(KEY, this.records);
  }

  private load(): HandinRecord[] {
    const raw = this.store.read(KEY);
    if (!Array.isArray(raw)) return [];
    return (raw as HandinRecord[]).filter(r =>
      typeof r?.uid === 'string' && Array.isArray(r.selections) && r.selections.length > 0 && Array.isArray(r.ticked)
      && !!r.round && !this.expired(r.round, r.startedAt));
  }

  private expired(round: RoundRef, startedAt: number): boolean {
    const close = new Date(round.closeTime).getTime();
    return Date.now() > (Number.isNaN(close) ? startedAt : close) + KEEP_AFTER_CLOSE_MS;
  }
}
