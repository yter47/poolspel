import { Component, inject, OnInit } from '@angular/core';
import { CurrencyPipe, DecimalPipe } from '@angular/common';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { MatIconModule } from '@angular/material/icon';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatSliderModule } from '@angular/material/slider';
import { FormsModule } from '@angular/forms';
import { SystemService } from '../../core/services/system.service';
import { DrawService } from '../../core/services/draw.service';
import { SavedSystemService } from '../../core/services/saved-system.service';
import { SystemSuggestion, MatchAnalysis } from '../../core/models/system.model';
import { Draw, GameType } from '../../core/models/draw.model';
import { GAME_OPTIONS, SegmentedComponent } from '../../shared/segmented.component';

@Component({
  selector: 'app-system',
  standalone: true,
  imports: [
    CurrencyPipe,
    DecimalPipe,
    FormsModule,
    MatProgressSpinnerModule,
    MatSnackBarModule,
    MatIconModule,
    MatTooltipModule,
    MatSliderModule,
    SegmentedComponent,
  ],
  templateUrl: './system.component.html',
})
export class SystemComponent implements OnInit {
  private readonly systemService = inject(SystemService);
  private readonly drawService = inject(DrawService);
  private readonly savedSystemService = inject(SavedSystemService);
  private readonly snackBar = inject(MatSnackBar);

  selectedGame: GameType = 'stryktipset';
  maxRows = 96;
  maxRowsInput = '96';
  suggestion: SystemSuggestion | null = null;
  analyses: MatchAnalysis[] = [];
  loading = false;
  saving = false;

  currentDraw: Draw | null = null;
  // Map from eventNumber → selected outcomes (empty = let algorithm decide)
  overrides = new Map<number, string[]>();

  systemName = '';
  saved = false;

  // Riskprofil: auto = välj nivån med högst förväntad återbetalning
  riskMode: 'auto' | 'manual' = 'auto';
  risk = 0.7;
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
    return this.overrides.size;
  }

  get currentRoundId(): number | null {
    return this.drawService.currentRoundId()[this.selectedGame];
  }

  get costSek(): number {
    return this.suggestion?.costSek ?? 0;
  }

  get rowPrice(): number {
    return this.currentDraw?.rowPrice || 1;
  }

  clearOverrides(): void {
    this.overrides = new Map();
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
    this.riskMode = 'manual';
    this.risk = value;
  }

  getOverrideOutcomes(eventNumber: number): string[] {
    return this.overrides.get(eventNumber) ?? [];
  }

  isOutcomeSelected(eventNumber: number, sign: string): boolean {
    return this.overrides.get(eventNumber)?.includes(sign) ?? false;
  }

  toggleOutcome(eventNumber: number, sign: string): void {
    const current = this.overrides.get(eventNumber) ?? [];
    let updated: string[];

    if (current.includes(sign)) {
      updated = current.filter(s => s !== sign);
    } else {
      updated = [...current, sign];
    }

    if (updated.length === 0) {
      this.overrides.delete(eventNumber);
    } else {
      this.overrides.set(eventNumber, updated);
    }
    // Trigger change detection
    this.overrides = new Map(this.overrides);
  }

  overrideLabel(eventNumber: number): string {
    const outcomes = this.overrides.get(eventNumber);
    if (!outcomes || outcomes.length === 0) return '';
    return outcomes.sort().join('/');
  }

  onGameChange(game: GameType): void {
    this.selectedGame = game;
    this.suggestion = null;
    this.analyses = [];
    this.overrides = new Map();
    this.currentDraw = null;
    this.expanded = new Set();
    this.saved = false;
    this.systemName = '';
    this.loadDraw();
  }

  onMaxRowsInput(): void {
    const val = parseInt(this.maxRowsInput, 10);
    if (!isNaN(val) && val > 0) {
      this.maxRows = val;
    }
  }

  setQuickRows(rows: number): void {
    this.maxRows = rows;
    this.maxRowsInput = rows.toString();
  }

  private loadDraw(): void {
    this.drawService.getCurrentDraw(this.selectedGame).subscribe({
      next: draw => this.currentDraw = draw,
      error: () => {}
    });
  }

  optimize(): void {
    this.loading = true;
    this.suggestion = null;
    this.analyses = [];
    this.expanded = new Set();
    this.saved = false;
    this.systemName = '';

    const overriddenEvents = [...this.overrides.entries()]
      .map(([eventNumber, outcomes]) => ({ eventNumber, outcomes }));

    this.systemService
      .optimizeSystem(this.selectedGame, this.maxRows, overriddenEvents, this.riskMode === 'auto' ? null : this.risk)
      .subscribe({
        next: (result) => {
          this.suggestion = result.suggestion;
          this.analyses = result.analyses;
          if (result.suggestion.riskAuto) this.risk = result.suggestion.riskUsed;
          this.loading = false;
          const note = this.overrideCount > 0 ? `, ${this.overrideCount} manuella val` : '';
          this.snackBar.open(
            `System optimerat – ${result.suggestion.totalRows} rader${note}`,
            'Stäng',
            { duration: 4000 }
          );
        },
        error: (err) => {
          this.loading = false;
          const msg = err.status === 504
            ? 'Optimeringen tog för lång tid – försök igen'
            : err.status === 404 && typeof err.error === 'string'
              ? err.error
              : 'Kunde inte optimera systemet.';
          this.snackBar.open(msg, 'Stäng', { duration: 8000, panelClass: ['snack-error'] });
        }
      });
  }

  saveSystem(): void {
    if (!this.suggestion || !this.currentRoundId || !this.systemName.trim()) return;

    this.saving = true;
    this.savedSystemService.saveSystem({
      roundId: this.currentRoundId,
      name: this.systemName.trim(),
      totalRows: this.suggestion.totalRows,
      costSek: this.costSek,
      selections: this.suggestion.selections,
      analysisJson: this.analyses.length > 0 ? JSON.stringify(this.analyses) : undefined,
    }).subscribe({
      next: () => {
        this.saving = false;
        this.saved = true;
        this.snackBar.open(`System "${this.systemName}" sparat!`, 'Stäng', { duration: 4000 });
      },
      error: (err) => {
        this.saving = false;
        this.snackBar.open(err.error?.message ?? 'Kunde inte spara systemet.', 'Stäng', { duration: 6000, panelClass: ['snack-error'] });
      }
    });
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
    return `1 på ${Math.round(1 / p).toLocaleString('sv-SE')}`;
  }

  formatPercent(p: number | null | undefined, digits = 0): string {
    if (p === null || p === undefined) return '–';
    return (p * 100).toFixed(digits) + '%';
  }

  formatRoi(roi: number | null | undefined): string {
    if (roi === null || roi === undefined) return '–';
    const pct = (roi * 100).toFixed(0);
    return roi >= 0 ? `+${pct}%` : `${pct}%`;
  }

  pct(p: { home: number; draw: number; away: number } | null | undefined, sign: string): number {
    if (!p) return 0;
    return sign === '1' ? p.home : sign === 'X' ? p.draw : p.away;
  }
}
