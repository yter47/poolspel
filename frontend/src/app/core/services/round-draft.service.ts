import { Injectable, inject } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { Observable, finalize, map, of, shareReplay, switchMap, tap, throwError, catchError } from 'rxjs';
import { Draw, GameType } from '../models/draw.model';
import {
  DraftChoices, GameDraft, KeptAnalysis, KeptSystem, PaidRequest, RoundRef,
} from '../models/round-draft.model';
import { OptimizationResult } from '../models/system.model';
import { AnalysisResult, AnalysisService } from './analysis.service';
import { ClockService } from './clock.service';
import { DrawService } from './draw.service';
import { LocalStoreService } from './local-store.service';
import { SystemSaveService } from './system-save.service';
import { SystemService } from './system.service';

export const MAX_ROWS = 20000;

/** Efter så här lång tid har oddsen och folkets spel ofta hunnit röra sig. */
export const OLD_AFTER_MS = 3 * 60 * 60_000;
/** Servern återanvänder Claudes svar så här länge (ClaudeCacheDuration i AnalysisService.cs). */
const CLAUDE_CACHE_MS = 30 * 60_000;
/** Svarar inte servern på så här länge visas det sparade utkastet ändå. */
const FALLBACK_MS = 6000;
/** Kontrollera omgången igen när appen kommer fram efter en längre paus. */
const RECHECK_MS = 5 * 60_000;

const SIGNS = ['1', 'X', '2'];
const GAME_KEY = 'poolspel.spel';

type Part = 'omgang' | 'analys' | 'val' | 'system' | 'pagar' | 'claude';
const partKey = (game: GameType, part: Part) => `poolspel.utkast.${game}.${part}`;

/** Omgången bytte mellan att användaren tryckte och att servern svarade. */
export class RoundChangedError extends Error {}

/** Vad användaren ska få veta när en optimering misslyckas. */
export function optimizeErrorText(err: unknown): string {
  if (err instanceof RoundChangedError) {
    return 'Omgången har bytts, så låsta tecken från den förra gäller inte. Kontrollera valen och optimera igen.';
  }
  const { status, error } = err as Partial<HttpErrorResponse>;
  if (status === 504) return 'Optimeringen tog för lång tid – försök igen';
  return status === 404 && typeof error === 'string' ? error : 'Kunde inte optimera systemet.';
}

const defaultChoices = (): DraftChoices => ({ locks: {}, maxRows: 96, riskMode: 'auto', risk: 0.7 });

const emptyDraft = (): GameDraft => ({
  draw: null, roundId: null, unverified: false, checking: false, noDrawMessage: null,
  analysis: null, choices: defaultChoices(), system: null,
  analyzing: false, optimizing: false, interrupted: null, claudeAt: null, droppedRound: null,
});

/**
 * Veckans arbete: analys, låsta tecken, inställningar och byggt system per spel.
 * Ligger här (inte i komponenterna) så att det finns kvar när man byter flik, och skrivs till
 * telefonens lagring så att det överlever en omladdning. Allt är märkt med omgångens nummer:
 * det läses bara in när servern säger att samma omgång fortfarande är aktuell.
 */
@Injectable({ providedIn: 'root' })
export class RoundDraftService {
  private readonly store = inject(LocalStoreService);
  private readonly drawService = inject(DrawService);
  private readonly analysisService = inject(AnalysisService);
  private readonly systemService = inject(SystemService);
  private readonly saves = inject(SystemSaveService);

  private readonly drafts: Record<GameType, GameDraft> = {
    stryktipset: emptyDraft(),
    europatipset: emptyDraft(),
  };
  private readonly checks = new Map<GameType, Observable<Draw>>();
  private game: GameType = this.store.read(GAME_KEY) === 'europatipset' ? 'europatipset' : 'stryktipset';

  private readonly checkedAt: Record<GameType, number> = { stryktipset: 0, europatipset: 0 };

  constructor() {
    // Appen kan ligga öppen över ett spelstopp, och då ska utkastet inte följa med in i nästa omgång
    inject(ClockService).ticks.subscribe(returned => {
      for (const game of ['stryktipset', 'europatipset'] as const) {
        const { draw } = this.drafts[game];
        if (!draw) continue;
        const close = new Date(draw.closeTime).getTime();
        const justClosed = close <= Date.now() && this.checkedAt[game] < close;
        if (justClosed || (returned && Date.now() - this.checkedAt[game] > RECHECK_MS)) {
          this.check(game).subscribe({ error: () => {} });
        }
      }
    });
  }

  /** Valt spel, gemensamt för Omgång, Analys och System. */
  get selectedGame(): GameType {
    return this.game;
  }

  set selectedGame(game: GameType) {
    this.game = game;
    this.store.write(GAME_KEY, game);
  }

  get storageFailed(): boolean {
    return this.store.failed;
  }

  of(game: GameType): GameDraft {
    return this.drafts[game];
  }

  /** Frågar servern vilken omgång som gäller och tar fram utkastet för den. */
  check(game: GameType): Observable<Draw> {
    const running = this.checks.get(game);
    if (running) return running;

    const draft = this.drafts[game];
    draft.checking = true;
    this.checkedAt[game] = Date.now();
    const fallback = draft.draw ? undefined : setTimeout(() => this.useStoredRound(game), FALLBACK_MS);

    const run = this.drawService.getCurrentDraw(game).pipe(
      tap({
        next: draw => this.useRound(game, draw, this.drawService.currentRoundId()[game]!, false),
        error: (err: HttpErrorResponse) => {
          if (err.status === 404) {
            Object.assign(draft, emptyDraft(), {
              analyzing: draft.analyzing, optimizing: draft.optimizing,
              noDrawMessage: typeof err.error === 'string' ? err.error : 'Ingen öppen omgång just nu.',
            });
          } else if (draft.draw) {
            draft.unverified = true;
          } else {
            this.useStoredRound(game);
          }
        },
      }),
      finalize(() => {
        clearTimeout(fallback);
        draft.checking = false;
        this.checks.delete(game);
      }),
      shareReplay(1),
    );
    this.checks.set(game, run);
    return run;
  }

  // --- Låsta tecken och inställningar -----------------------------------

  locksOf(game: GameType, eventNumber: number): string[] {
    return this.drafts[game].choices.locks[eventNumber] ?? [];
  }

  lockCount(game: GameType): number {
    return Object.keys(this.drafts[game].choices.locks).length;
  }

  toggleLock(game: GameType, eventNumber: number, sign: string): void {
    const current = this.locksOf(game, eventNumber);
    const next = SIGNS.filter(s => (s === sign) !== current.includes(s));
    const locks = { ...this.drafts[game].choices.locks };
    if (next.length > 0) locks[eventNumber] = next;
    else delete locks[eventNumber];
    this.setChoices(game, { locks });
  }

  setChoices(game: GameType, change: Partial<DraftChoices>): void {
    const draft = this.drafts[game];
    draft.choices = { ...draft.choices, ...change };
    this.write(game, 'val', draft.choices);
  }

  setSystemName(game: GameType, name: string): void {
    const draft = this.drafts[game];
    if (!draft.system) return;
    draft.system = { ...draft.system, name };
    this.write(game, 'system', draft.system);
  }

  /** true när låsningar eller inställningar har ändrats sedan systemet byggdes. */
  systemOutdated(game: GameType): boolean {
    const { system, choices } = this.drafts[game];
    return !!system && system.basis !== basisOf(choices);
  }

  hasWork(game: GameType): boolean {
    const d = this.drafts[game];
    return !!d.analysis || !!d.system || basisOf(d.choices) !== basisOf(defaultChoices());
  }

  /** Slänger analys, låsningar, inställningar och bygget för omgången. Sparade system rörs inte. */
  startOver(game: GameType): void {
    const draft = this.drafts[game];
    if (draft.analyzing || draft.optimizing) return;
    draft.analysis = null;
    draft.choices = defaultChoices();
    draft.system = null;
    draft.interrupted = null;
    for (const part of ['analys', 'val', 'system', 'pagar'] as const) this.store.remove(partKey(game, part));
  }

  // --- Anrop som kan kosta pengar ---------------------------------------

  /** Väntas servern återanvända Claudes svar, så att ett nytt anrop inte kostar något? */
  claudeLikelyCached(game: GameType): boolean {
    const at = this.drafts[game].claudeAt;
    return at !== null && Date.now() - at < CLAUDE_CACHE_MS;
  }

  /** Ett återanvänt svar förlänger inte serverns tid, så tiden räknas från det första. */
  private noteClaudeUse(game: GameType): void {
    if (this.claudeLikelyCached(game)) return;
    this.drafts[game].claudeAt = Date.now();
    this.write(game, 'claude', this.drafts[game].claudeAt);
  }

  /**
   * Analyserar omgången. Den tidigare analysen ligger kvar tills en ny har kommit, och även om
   * Claude inte svarade den här gången ('kept' = den gamla behölls av det skälet).
   */
  analyze(game: GameType): Observable<{ count: number; kept: boolean; result: AnalysisResult }> {
    const draft = this.drafts[game];
    draft.analyzing = true;
    let sent = false;
    return this.check(game).pipe(
      switchMap(() => {
        sent = true;
        this.begin(game, 'analysis');
        return this.analysisService.analyzeDrawWithStats(game);
      }),
      switchMap(result => this.ensureRound(game, result.analyses).pipe(map(() => result))),
      map(result => {
        if (result.claudeStatus === 'ok') this.noteClaudeUse(game);
        const failed = !['ok', 'off'].includes(result.claudeStatus);
        const kept = failed && draft.analysis?.claudeStatus === 'ok';
        if (!kept) this.keepAnalysis(game, { ...result, at: Date.now() });
        return { count: result.analyses.length, kept, result };
      }),
      tap({ next: () => this.settle(game), error: err => this.settle(game, err, sent ? 'analysis' : undefined) }),
      finalize(() => (draft.analyzing = false)),
    );
  }

  /** Bygger ett system av låsningarna och inställningarna i utkastet. Det förra ligger kvar om det misslyckas. */
  optimize(game: GameType): Observable<OptimizationResult> {
    const draft = this.drafts[game];
    const before = draft.draw?.drawNumber;
    draft.optimizing = true;
    let choices = draft.choices;
    let sentFor = '';
    let sent = false;
    return this.check(game).pipe(
      switchMap(draw => {
        if (before !== undefined && before !== draw.drawNumber) return throwError(() => new RoundChangedError());
        choices = draft.choices;
        sentFor = draw.drawNumber;
        sent = true;
        this.begin(game, 'system');
        const locks = Object.entries(choices.locks).map(([nr, outcomes]) => ({ eventNumber: Number(nr), outcomes }));
        return this.systemService.optimizeSystem(
          game, choices.maxRows, locks, choices.riskMode === 'auto' ? null : choices.risk);
      }),
      switchMap(result => this.ensureRound(game, result.suggestion.selections).pipe(map(() => result))),
      tap(result => {
        // Låsningarna gällde matcherna i omgången som var aktuell när anropet gick iväg
        if (draft.draw?.drawNumber !== sentFor) throw new RoundChangedError();
        const at = Date.now();
        if (result.analyses.some(a => a.claudeAdjustment !== null)) this.noteClaudeUse(game);
        draft.system = {
          uid: `${game}-${sentFor}-${at.toString(36)}`,
          round: this.roundRef(game)!,
          suggestion: result.suggestion,
          analyses: result.analyses,
          at,
          name: '',
          basis: basisOf(choices),
        };
        this.write(game, 'system', draft.system);
        if (result.suggestion.riskAuto) this.setChoices(game, { risk: result.suggestion.riskUsed });
        if (!draft.analysis && result.analyses.length > 0) {
          this.keepAnalysis(game, { analyses: result.analyses, claudeStatus: null, at });
        }
      }),
      tap({ next: () => this.settle(game), error: err => this.settle(game, err, sent ? 'system' : undefined) }),
      finalize(() => (draft.optimizing = false)),
    );
  }

  /** Sparar det byggda systemet i Mina system. Ger systemets id. */
  save(game: GameType): Observable<number> {
    const system = this.drafts[game].system;
    if (!system) return throwError(() => new Error('Inget system att spara'));
    return this.saves.save(system.uid, system.round, {
      roundId: system.round.roundId,
      name: system.name.trim(),
      totalRows: system.suggestion.totalRows,
      costSek: system.suggestion.costSek,
      selections: system.suggestion.selections,
      analysisJson: analysisJsonOf(system),
    });
  }

  dismissInterrupted(game: GameType): void {
    this.drafts[game].interrupted = null;
  }

  dismissDropped(game: GameType): void {
    this.drafts[game].droppedRound = null;
  }

  // --- Omgången ----------------------------------------------------------

  private roundRef(game: GameType): RoundRef | null {
    const { draw, roundId } = this.drafts[game];
    return draw && roundId !== null ? { game, drawNumber: draw.drawNumber, roundId, closeTime: draw.closeTime } : null;
  }

  private useRound(game: GameType, draw: Draw, roundId: number, unverified: boolean): void {
    const draft = this.drafts[game];
    const previous = draft.draw?.drawNumber;
    draft.draw = draw;
    draft.roundId = roundId;
    draft.unverified = unverified;
    draft.noDrawMessage = null;

    if (previous !== draw.drawNumber) {
      const dropped = previous !== undefined
        ? (draft.analysis || draft.system || this.lockCount(game) > 0 ? previous : null)
        : this.storedWorkFrom(game);
      draft.droppedRound = dropped !== draw.drawNumber ? dropped : null;

      const analysis = this.readPart(game, 'analys', draw.drawNumber) as KeptAnalysis | null;
      const system = this.readPart(game, 'system', draw.drawNumber) as KeptSystem | null;
      const pending = this.readPart(game, 'pagar', draw.drawNumber) as PaidRequest | null;
      draft.analysis = Array.isArray(analysis?.analyses) && typeof analysis?.at === 'number' ? analysis : null;
      draft.system = Array.isArray(system?.suggestion?.selections) && typeof system?.uid === 'string' && system.round
        ? system : null;
      draft.choices = readChoices(this.readPart(game, 'val', draw.drawNumber), draw);
      const claudeAt = this.readPart(game, 'claude', draw.drawNumber);
      draft.claudeAt = typeof claudeAt === 'number' ? claudeAt : null;
      draft.interrupted = !draft.analyzing && !draft.optimizing && (pending === 'analysis' || pending === 'system')
        ? pending : null;

      // Rensa det som hör till en annan omgång, så att det aldrig kan dyka upp igen
      for (const part of ['analys', 'val', 'system', 'pagar', 'claude'] as const) {
        const raw = this.store.read(partKey(game, part)) as { drawNumber?: unknown } | null;
        if (raw && raw.drawNumber !== draw.drawNumber) this.store.remove(partKey(game, part));
      }
      if (draft.interrupted) this.store.remove(partKey(game, 'pagar'));
    }
    if (!unverified) this.write(game, 'omgang', { draw, roundId });
  }

  /** Utan kontakt med servern: visa utkastet om dess omgång fortfarande är öppen. */
  private useStoredRound(game: GameType): void {
    if (this.drafts[game].draw) return;
    const raw = this.store.read(partKey(game, 'omgang')) as { value?: { draw?: Draw; roundId?: number } } | null;
    const draw = raw?.value?.draw;
    const roundId = raw?.value?.roundId;
    if (!draw || typeof roundId !== 'number' || !Array.isArray(draw.matches)) return;
    if (!(new Date(draw.closeTime).getTime() > Date.now())) return;
    this.useRound(game, draw, roundId, true);
  }

  /** Svaret säger inte vilken omgång det gäller, så jämför matcherna och hämta om omgången vid behov. */
  private ensureRound(game: GameType, matches: { eventNumber: number; homeTeam: string; awayTeam: string }[]): Observable<void> {
    const fits = () => {
      const own = this.drafts[game].draw?.matches ?? [];
      return own.length === matches.length && matches.every(m =>
        own.some(o => o.eventNumber === m.eventNumber && o.homeTeam === m.homeTeam && o.awayTeam === m.awayTeam));
    };
    if (fits()) return of(undefined);
    return this.check(game).pipe(map(() => {
      if (!fits()) throw new RoundChangedError();
    }));
  }

  private keepAnalysis(game: GameType, analysis: KeptAnalysis): void {
    this.drafts[game].analysis = analysis;
    this.write(game, 'analys', analysis);
  }

  // --- Avbrutna anrop ----------------------------------------------------

  private begin(game: GameType, kind: PaidRequest): void {
    this.drafts[game].interrupted = null;
    this.write(game, 'pagar', kind);
  }

  private settle(game: GameType, err?: unknown, kind?: PaidRequest): void {
    this.store.remove(partKey(game, 'pagar'));
    // Status 0 = svaret kom aldrig fram, t.ex. för att telefonen pausade appen
    if (kind && err instanceof HttpErrorResponse && err.status === 0) this.drafts[game].interrupted = kind;
  }

  // --- Lagring -----------------------------------------------------------

  private write(game: GameType, part: Part, value: unknown): void {
    const drawNumber = this.drafts[game].draw?.drawNumber;
    if (drawNumber === undefined) return;
    this.store.write(partKey(game, part), { v: 1, drawNumber, value });
  }

  private readPart(game: GameType, part: Part, drawNumber: string): unknown {
    const raw = this.store.read(partKey(game, part)) as { v?: number; drawNumber?: string; value?: unknown } | null;
    return raw?.v === 1 && raw.drawNumber === drawNumber ? raw.value ?? null : null;
  }

  /** Numret på omgången som det sparade arbetet hör till, om det finns något värt att nämna. */
  private storedWorkFrom(game: GameType): string | null {
    for (const part of ['analys', 'system', 'val'] as const) {
      const raw = this.store.read(partKey(game, part)) as { drawNumber?: string; value?: Partial<DraftChoices> } | null;
      if (!raw?.drawNumber) continue;
      if (part === 'val' && Object.keys(raw.value?.locks ?? {}).length === 0) continue;
      return raw.drawNumber;
    }
    return null;
  }
}

/** Det i valen som påverkar bygget. Automatisk risk räknas fram, så den sparade nivån spelar ingen roll då. */
function basisOf(c: DraftChoices): string {
  const locks = Object.entries(c.locks).map(([nr, s]) => `${nr}:${s.join('')}`).join(',');
  return `${c.maxRows}|${c.riskMode === 'auto' ? 'auto' : c.risk}|${locks}`;
}

export function analysisJsonOf(system: KeptSystem): string | undefined {
  return system.analyses.length > 0 ? JSON.stringify(system.analyses) : undefined;
}

function readChoices(raw: unknown, draw: Draw): DraftChoices {
  const result = defaultChoices();
  const kept = raw as Partial<DraftChoices> | null;
  if (!kept || typeof kept !== 'object') return result;
  if (typeof kept.maxRows === 'number' && kept.maxRows >= 1 && kept.maxRows <= MAX_ROWS) result.maxRows = kept.maxRows;
  if (kept.riskMode === 'manual') result.riskMode = 'manual';
  if (typeof kept.risk === 'number' && kept.risk >= 0 && kept.risk <= 1) result.risk = kept.risk;
  for (const { eventNumber } of draw.matches) {
    const signs = kept.locks?.[eventNumber];
    if (!Array.isArray(signs)) continue;
    const valid = SIGNS.filter(s => signs.includes(s));
    if (valid.length > 0) result.locks[eventNumber] = valid;
  }
  return result;
}
