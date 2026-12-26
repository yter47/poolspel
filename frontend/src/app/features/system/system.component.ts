import { Component, inject, OnInit } from '@angular/core';
import { CurrencyPipe, DatePipe, DecimalPipe } from '@angular/common';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { MatIconModule } from '@angular/material/icon';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatSliderModule } from '@angular/material/slider';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { HandinService } from '../../core/services/handin.service';
import { MAX_ROWS, RoundDraftService, optimizeErrorText } from '../../core/services/round-draft.service';
import { SystemSaveService } from '../../core/services/system-save.service';
import { GameDraft, HandinRecord } from '../../core/models/round-draft.model';
import { SystemSuggestion, MatchAnalysis } from '../../core/models/system.model';
import { Draw, GameType } from '../../core/models/draw.model';
import { DeadlineComponent } from '../../shared/deadline.component';
import { DraftStatusComponent } from '../../shared/draft-status.component';
import { GAME_OPTIONS, SegmentedComponent } from '../../shared/segmented.component';

/** Hela femtal i procent. Osäkerheten är mycket större än så. */
const roundRoi = (roi: number) => Math.round(roi * 20) * 5;
const signed = (percent: number) => percent > 0 ? `+${percent}` : percent < 0 ? `−${-percent}` : '0';
const millions = (sek: number) => `${(sek / 1e6).toLocaleString('sv-SE', { maximumFractionDigits: 1 })} miljoner kr`;

@Component({
  selector: 'app-system',
  standalone: true,
  imports: [
    CurrencyPipe,
    DatePipe,
    DecimalPipe,
    FormsModule,
    MatProgressSpinnerModule,
    MatSnackBarModule,
    MatIconModule,
    MatTooltipModule,
    MatSliderModule,
    SegmentedComponent,
    DeadlineComponent,
    DraftStatusComponent,
  ],
  templateUrl: './system.component.html',
})
export class SystemComponent implements OnInit {
  readonly drafts = inject(RoundDraftService);
  private readonly saves = inject(SystemSaveService);
  private readonly handin = inject(HandinService);
  private readonly router = inject(Router);
  private readonly snackBar = inject(MatSnackBar);

  selectedGame: GameType = this.drafts.selectedGame;
  maxRowsInput = '96';

  // Allt nedan ligger i utkastet, så att det finns kvar efter flikbyte och omladdning
  get draft(): GameDraft { return this.drafts.of(this.selectedGame); }
  get suggestion(): SystemSuggestion | null { return this.draft.system?.suggestion ?? null; }
  get analyses(): MatchAnalysis[] { return this.draft.system?.analyses ?? []; }
  get currentDraw(): Draw | null { return this.draft.draw; }
  get loading(): boolean { return this.draft.optimizing; }

  get maxRows(): number { return this.draft.choices.maxRows; }
  set maxRows(maxRows: number) { this.drafts.setChoices(this.selectedGame, { maxRows }); }

  // Riskprofil: auto = välj nivån med högst förväntad återbetalning
  get riskMode(): 'auto' | 'manual' { return this.draft.choices.riskMode; }
  set riskMode(riskMode: 'auto' | 'manual') { this.drafts.setChoices(this.selectedGame, { riskMode }); }
  get risk(): number { return this.draft.choices.risk; }
  set risk(risk: number) { this.drafts.setChoices(this.selectedGame, { risk }); }

  get systemName(): string {
    const system = this.draft.system;
    return system ? this.saves.savedName(system.uid) ?? system.name : '';
  }
  set systemName(name: string) { this.drafts.setSystemName(this.selectedGame, name); }
  get saved(): boolean { return !!this.draft.system && this.saves.savedId(this.draft.system.uid) !== null; }
  get saving(): boolean { return !!this.draft.system && this.saves.isSaving(this.draft.system.uid); }

  /** Påbörjad eller avslutad inmatning av det visade systemet. */
  get handinRecord(): HandinRecord | undefined {
    return this.draft.system ? this.handin.findDraft(this.draft.system) : undefined;
  }

  readonly riskPresets = [
    { label: 'Skräll', value: 0.3 },
    { label: 'Värde', value: 0.5 },
    { label: 'Balans', value: 0.7 },
    { label: 'Säker', value: 0.9 },
  ];

  readonly quickRowOptions = [8, 16, 32, 48, 64, 96, 128, 192, 256, 384, 512];
  readonly signOptions = ['1', 'X', '2'];
  readonly gameOptions = GAME_OPTIONS;

  /** Visar listan där man låser egna tecken. */
  showSignPicker = false;

  /** Kupongrader som är utfällda. */
  expanded = new Set<number>();

  ngOnInit(): void {
    this.loadDraw();
    this.maxRowsInput = String(this.maxRows);
  }

  get gameLabel(): string {
    return this.selectedGame === 'stryktipset' ? 'Stryktipset' : 'Europatipset';
  }

  get garderedCount(): number {
    return this.suggestion?.selections.filter(s => s.isGardered).length ?? 0;
  }

  get helGarderedCount(): number {
    return this.suggestion?.selections.filter(s => s.selectedOutcomes.length === 3).length ?? 0;
  }

  get doubleGarderedCount(): number {
    return this.suggestion?.selections.filter(s => s.selectedOutcomes.length === 2).length ?? 0;
  }

  get overrideCount(): number {
    return this.drafts.lockCount(this.selectedGame);
  }

  get costSek(): number {
    return this.suggestion?.costSek ?? 0;
  }

  /** Väntat resultat som intervall, eller null när det inte ska visas. */
  get returnRange(): { low: number; high: number; text: string; back: string } | null {
    const m = this.suggestion?.metrics;
    if (!m || m.roiLow == null || m.roiHigh == null) return null;
    const low = roundRoi(m.roiLow);
    const high = roundRoi(m.roiHigh);
    const kr = (roi: number) => Math.round(m.costSek * (1 + roi / 100)).toLocaleString('sv-SE');
    return {
      low, high,
      text: low === high ? `${signed(low)} %` : `${signed(low)} till ${signed(high)} %`,
      back: `${low === high ? kr(low) : `${kr(low)}–${kr(high)}`} kr tillbaka på ${Math.round(m.costSek).toLocaleString('sv-SE')} kr`,
    };
  }

  /** Vad siffrorna bygger på, eller varför de inte visas. */
  get returnText(): string | null {
    const m = this.suggestion?.metrics;
    if (!m) return null;
    if (m.returnNote === 'early' && m.turnoverSek) {
      const share = Math.floor(100 * (m.currentTurnoverSek ?? 0) / m.turnoverSek);
      return `Beräknat resultat visas när ungefär en fjärdedel av den väntade omsättningen, ${millions(m.turnoverSek)}, är inne. `
        + `Nu är det ${share} %, och folkets fördelning hinner ändras mycket till spelstopp.`;
    }
    if (m.returnNote === 'no-history') {
      return 'Beräknat resultat visas inte, eftersom omsättningen i tidigare omgångar inte gick att hämta.';
    }
    if (!this.returnRange || !m.turnoverSek) return null;

    const rollover = m.rolloverSek == null
      ? ' Förra omgången är inte avgjord, så en eventuell rullpott är inte med.'
      : m.rolloverSek > 0 ? ` ${millions(m.rolloverSek)} från förra omgången ligger i potten för 13 rätt.` : '';
    return `Räknat på ${millions(m.turnoverSek)} i omsättning vid spelstopp.${rollover} `
      + 'Intervallet visar hur osäker beräkningen är. Den är inte bevisad mot verkliga utfall, och de flesta omgångar slutar med förlust.';
  }

  get rowPrice(): number {
    return this.currentDraw?.rowPrice || 1;
  }

  clearOverrides(): void {
    this.drafts.setChoices(this.selectedGame, { locks: {} });
  }

  toggleExpanded(eventNumber: number): void {
    const next = new Set(this.expanded);
    if (!next.delete(eventNumber)) next.add(eventNumber);
    this.expanded = next;
  }

  get riskLabel(): string {
    return this.describeRisk(this.risk);
  }

  describeRisk(value: number): string {
    if (value >= 0.85) return 'Säker – maximerar chansen till 13 rätt';
    if (value >= 0.65) return 'Balans';
    if (value >= 0.45) return 'Värde – prioriterar underspelade tecken';
    return 'Skräll – jagar höga utdelningar';
  }

  setRisk(value: number): void {
    this.drafts.setChoices(this.selectedGame, { riskMode: 'manual', risk: value });
  }

  getOverrideOutcomes(eventNumber: number): string[] {
    return this.drafts.locksOf(this.selectedGame, eventNumber);
  }

  isOutcomeSelected(eventNumber: number, sign: string): boolean {
    return this.getOverrideOutcomes(eventNumber).includes(sign);
  }

  toggleOutcome(eventNumber: number, sign: string): void {
    this.drafts.toggleLock(this.selectedGame, eventNumber, sign);
  }

  onGameChange(game: GameType): void {
    this.selectedGame = game;
    this.drafts.selectedGame = game;
    this.expanded = new Set();
    this.maxRowsInput = String(this.maxRows);
    this.loadDraw();
  }

  onMaxRowsInput(): void {
    const val = parseInt(this.maxRowsInput, 10);
    if (!isNaN(val) && val > 0) {
      this.maxRows = Math.min(val, MAX_ROWS);
    }
  }

  setQuickRows(rows: number): void {
    this.maxRows = rows;
    this.maxRowsInput = rows.toString();
  }

  private loadDraw(): void {
    const game = this.selectedGame;
    const done = () => {
      if (game === this.selectedGame) this.maxRowsInput = String(this.maxRows);
    };
    this.drafts.check(game).subscribe({ next: done, error: done });
  }

  optimize(): void {
    this.expanded = new Set();
    this.drafts.optimize(this.selectedGame).subscribe({
      next: ({ suggestion }) => {
        const locked = suggestion.selections.filter(s => s.isLocked).length;
        const note = locked > 0 ? `, ${locked} manuella val` : '';
        this.snackBar.open(`System optimerat – ${suggestion.totalRows} rader${note}`, 'Stäng', { duration: 4000 });
      },
      error: (err) => {
        this.snackBar.open(optimizeErrorText(err), 'Stäng', { duration: 8000, panelClass: ['snack-error'] });
      }
    });
  }

  saveSystem(): void {
    if (!this.suggestion || !this.systemName.trim() || this.saving) return;

    const name = this.systemName.trim();
    this.drafts.save(this.selectedGame).subscribe({
      next: () => this.snackBar.open(`System "${name}" sparat!`, 'Stäng', { duration: 4000 }),
      error: (err) => this.snackBar.open(
        typeof err.error === 'string' ? err.error : 'Kunde inte spara systemet. Det ligger kvar här, så försök igen.',
        'Stäng', { duration: 6000, panelClass: ['snack-error'] }),
    });
  }

  startHandin(): void {
    const { system, draw } = this.draft;
    if (!system) return;
    this.router.navigate(['/lamna-in', this.handin.startDraft(system, draw?.closeTime ?? system.round.closeTime)]);
  }

  getAnalysis(eventNumber: number): MatchAnalysis | undefined {
    return this.analyses.find(a => a.eventNumber === eventNumber);
  }

  confidenceLabel(c: string): string {
    return c === 'high' ? 'Hög' : c === 'medium' ? 'Medel' : 'Låg';
  }

  formatProb(val: number): string {
    return (val * 100).toFixed(0) + '%';
  }

  copySystem(): void {
    if (!this.suggestion) return;

    const header = this.gameLabel;
    const lines = this.suggestion.selections.map(sel => {
      const num = sel.eventNumber.toString().padStart(2, ' ');
      const teams = `${sel.homeTeam} – ${sel.awayTeam}`;
      const outcomes = sel.selectedOutcomes.join('/');
      const lock = sel.isLocked ? ' 🔒' : '';
      return `${num}. ${teams.padEnd(35)} ${outcomes}${lock}`;
    });

    const text = [header, ...lines, '', `Rader: ${this.suggestion.totalRows}`].join('\n');
    navigator.clipboard.writeText(text).then(() => {
      this.snackBar.open('System kopierat!', undefined, { duration: 2500 });
    });
  }

  /** Värdekvot p/folket, t.ex. "1.24×". */
  formatValue(value: number): string {
    return `${value.toFixed(2)}×`;
  }

  valueClass(value: number): string {
    if (value >= 1.1) return 'pos';
    if (value <= 0.9) return 'neg';
    return '';
  }

  ratioTone(value: number): string {
    if (value >= 1.2) return 'pos';
    if (value <= 0.8) return 'neg';
    return 'neu';
  }

  /** Små sannolikheter som "1 på 2 300", större som procent. */
  formatChance(p: number): string {
    if (p <= 0) return '–';
    if (p >= 0.01) return (p * 100).toFixed(1) + '%';
    if (p <= 1e-6) return `1 på ${(1e-6 / p).toLocaleString('sv-SE', { maximumFractionDigits: 1 })} milj`;
    return `1 på ${Math.round(1 / p).toLocaleString('sv-SE')}`;
  }

  formatPercent(p: number | null | undefined, digits = 0): string {
    if (p === null || p === undefined) return '–';
    return (p * 100).toFixed(digits) + '%';
  }

  formatRoi(roi: number | null | undefined): string {
    if (roi === null || roi === undefined) return '–';
    return `${signed(roundRoi(roi))} %`;
  }

  pct(p: { home: number; draw: number; away: number } | null | undefined, sign: string): number {
    if (!p) return 0;
    return sign === '1' ? p.home : sign === 'X' ? p.draw : p.away;
  }
}
