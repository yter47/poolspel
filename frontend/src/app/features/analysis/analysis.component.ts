import { Component, ElementRef, OnInit, inject } from '@angular/core';
import { DatePipe, DecimalPipe } from '@angular/common';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { MatIconModule } from '@angular/material/icon';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatSliderModule } from '@angular/material/slider';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { ClaudeStatus } from '../../core/services/analysis.service';
import { RoundChangedError, RoundDraftService } from '../../core/services/round-draft.service';
import { MatchAnalysis, Probability, Sign, pick } from '../../core/models/analysis.model';
import { GameType } from '../../core/models/draw.model';
import { GameDraft } from '../../core/models/round-draft.model';
import { DeadlineComponent } from '../../shared/deadline.component';
import { DraftStatusComponent } from '../../shared/draft-status.component';
import { GAME_OPTIONS, SegmentedComponent } from '../../shared/segmented.component';

type SortColumn = 'edge' | 'value' | 'confidence' | null;
type SortDir = 'asc' | 'desc';
type ConfidenceFilter = 'all' | 'high' | 'medium' | 'low';

const CONFIDENCE_ORDER: Record<string, number> = { high: 3, medium: 2, low: 1 };

@Component({
  selector: 'app-analysis',
  standalone: true,
  imports: [
    DatePipe,
    DecimalPipe,
    FormsModule,
    RouterLink,
    MatProgressSpinnerModule,
    MatSnackBarModule,
    MatIconModule,
    MatTooltipModule,
    MatSliderModule,
    SegmentedComponent,
    DeadlineComponent,
    DraftStatusComponent,
  ],
  templateUrl: './analysis.component.html',
})
export class AnalysisComponent implements OnInit {
  readonly drafts = inject(RoundDraftService);
  private readonly host: ElementRef<HTMLElement> = inject(ElementRef);
  private readonly snackBar = inject(MatSnackBar);

  selectedGame: GameType = this.drafts.selectedGame;

  /** Användaren tryckte på Analysera fast det redan finns en analys. */
  confirming = false;

  get draft(): GameDraft {
    return this.drafts.of(this.selectedGame);
  }

  get analyses(): MatchAnalysis[] {
    return this.draft.analysis?.analyses ?? [];
  }

  get loading(): boolean {
    return this.draft.analyzing;
  }

  // Sortering
  sortColumn: SortColumn = null;
  sortDir: SortDir = 'desc';

  // Filtrering
  minEdge = 0;
  confidenceFilter: ConfidenceFilter = 'all';

  readonly gameOptions = GAME_OPTIONS;
  readonly signs: Sign[] = ['1', 'X', '2'];
  readonly pick = pick;

  readonly sortOptions: { key: SortColumn; label: string }[] = [
    { key: null, label: 'Matchnr' },
    { key: 'value', label: 'Värde' },
    { key: 'edge', label: 'Edge' },
    { key: 'confidence', label: 'Säkerhet' },
  ];

  readonly confidenceOptions: { value: ConfidenceFilter; label: string }[] = [
    { value: 'all', label: 'Alla' },
    { value: 'high', label: 'Hög' },
    { value: 'medium', label: 'Medel' },
    { value: 'low', label: 'Låg' },
  ];

  ngOnInit(): void {
    this.drafts.check(this.selectedGame).subscribe({ error: () => {} });
  }

  /** Matcher vars motivering är utfälld. */
  expanded = new Set<number>();

  get gameLabel(): string {
    return this.selectedGame === 'stryktipset' ? 'Stryktipset' : 'Europatipset';
  }

  get filteredAndSorted(): MatchAnalysis[] {
    let result = this.analyses;

    if (this.confidenceFilter !== 'all') {
      result = result.filter(a => a.confidence === this.confidenceFilter);
    }
    if (this.minEdge > 0) {
      result = result.filter(a => this.maxAbsEdge(a) >= this.minEdge);
    }

    if (this.sortColumn === 'edge') {
      result = [...result].sort((a, b) => {
        const diff = this.maxAbsEdge(b) - this.maxAbsEdge(a);
        return this.sortDir === 'desc' ? diff : -diff;
      });
    } else if (this.sortColumn === 'value') {
      result = [...result].sort((a, b) => {
        const diff = this.maxRatio(b) - this.maxRatio(a);
        return this.sortDir === 'desc' ? diff : -diff;
      });
    } else if (this.sortColumn === 'confidence') {
      result = [...result].sort((a, b) => {
        const diff = (CONFIDENCE_ORDER[b.confidence] ?? 0) - (CONFIDENCE_ORDER[a.confidence] ?? 0);
        return this.sortDir === 'desc' ? diff : -diff;
      });
    }

    return result;
  }

  get activeFilterCount(): number {
    let count = 0;
    if (this.minEdge > 0) count++;
    if (this.confidenceFilter !== 'all') count++;
    return count;
  }

  /** Klick på aktiv sortering vänder riktningen, annars byts kolumn. */
  setSort(col: SortColumn): void {
    if (this.sortColumn === col) {
      if (col !== null) this.sortDir = this.sortDir === 'desc' ? 'asc' : 'desc';
    } else {
      this.sortColumn = col;
      this.sortDir = 'desc';
    }
  }

  toggleExpanded(eventNumber: number): void {
    const next = new Set(this.expanded);
    if (!next.delete(eventNumber)) next.add(eventNumber);
    this.expanded = next;
  }

  resetFilters(): void {
    this.minEdge = 0;
    this.confidenceFilter = 'all';
    this.sortColumn = null;
  }

  onGameChange(game: GameType): void {
    this.selectedGame = game;
    this.drafts.selectedGame = game;
    this.drafts.check(game).subscribe({ error: () => {} });
    this.confirming = false;
    this.expanded = new Set();
    this.resetFilters();
  }

  /** Status för Claude-steget i den visade analysen (null när den är okänd). */
  get claudeStatus(): ClaudeStatus | null {
    return this.draft.analysis?.claudeStatus ?? null;
  }

  /** Varningstext när Claude inte kunde användas; null när allt är som det ska. */
  get claudeWarning(): string | null {
    switch (this.claudeStatus) {
      case 'no-credits':
        return 'Claude-saldot är slut (eller en utgiftsgräns är nådd). Analysen körs utan AI-justeringar och motiveringar – fyll på under Billing i Claude Console.';
      case 'auth':
        return 'Claude API-nyckeln fungerar inte. Analysen körs utan AI-justeringar – kontrollera nyckeln i Claude Console.';
      case 'refused':
      case 'error':
        return 'Claude svarade inte den här gången. Analysen körs utan AI-justeringar – försök igen om en stund.';
      default:
        return null;
    }
  }

  /** En analys kan kosta pengar, så en som redan finns görs aldrig om utan en extra fråga. */
  requestAnalysis(): void {
    if (this.draft.analysis) {
      this.confirming = true;
      this.focus('.confirm [data-first]');
    } else {
      this.analyze();
    }
  }

  cancelConfirm(): void {
    this.confirming = false;
    this.focus('.btn-cta');
  }

  private focus(selector: string): void {
    setTimeout(() => this.host.nativeElement.querySelector<HTMLElement>(selector)?.focus());
  }

  analyze(): void {
    this.confirming = false;
    this.drafts.analyze(this.selectedGame).subscribe({
      next: ({ count, kept }) => {
        if (kept) {
          this.snackBar.open('Claude svarade inte den här gången, så den tidigare analysen ligger kvar.', 'Stäng',
            { duration: 10000, panelClass: ['snack-warn'] });
        } else {
          this.snackBar.open(`Analys klar – ${count} matcher analyserade`, 'Stäng', { duration: 4000 });
        }
      },
      error: (err) => {
        const msg = err instanceof RoundChangedError
          ? 'Omgången byttes under tiden. Försök igen.'
          : err.status === 504
            ? 'Analysen tog för lång tid – försök igen'
            : err.status === 404 && typeof err.error === 'string'
              ? err.error
              : 'Kunde inte genomföra analysen. Kontrollera att backend körs.';
        this.snackBar.open(msg, 'Stäng', { duration: 8000, panelClass: ['snack-error'] });
        console.error('Analysfel:', err);
      }
    });
  }

  // ---------------------------------------------------------------------------
  // Låsta tecken
  // ---------------------------------------------------------------------------

  isLocked(a: MatchAnalysis, sign: Sign): boolean {
    return this.drafts.locksOf(this.selectedGame, a.eventNumber).includes(sign);
  }

  lockText(a: MatchAnalysis): string {
    const signs = this.drafts.locksOf(this.selectedGame, a.eventNumber);
    return signs.length > 0 ? `Låst: ${signs.join(' och ').replace('1 och X och 2', '1, X och 2')}` : 'Inget låst, optimeraren väljer';
  }

  toggleLock(a: MatchAnalysis, sign: Sign): void {
    this.drafts.toggleLock(this.selectedGame, a.eventNumber, sign);
  }

  // ---------------------------------------------------------------------------
  // Poisson-helpers
  // ---------------------------------------------------------------------------

  /** Vilket utfall Poisson-modellen föredrar baserat på högst sannolikhet. */
  poissonFavorite(p: Probability): '1' | 'X' | '2' {
    if (p.home >= p.draw && p.home >= p.away) return '1';
    if (p.draw >= p.home && p.draw >= p.away) return 'X';
    return '2';
  }

  /**
   * Jämför modellens favorit med marknadens (oddsens) favorit.
   * 'agree' = samma utfall, 'disagree' = olika.
   */
  poissonAgreement(a: MatchAnalysis): 'agree' | 'disagree' | 'nodata' {
    if (!a.poissonProbability) return 'nodata';
    const reference = a.marketProbability ?? a.statisticalProbability;
    return this.poissonFavorite(a.poissonProbability) === this.poissonFavorite(reference) ? 'agree' : 'disagree';
  }

  /** Tooltip för Poisson-cellen med λ-värden och full sannolikhetsfördelning. */
  poissonTooltip(a: MatchAnalysis): string {
    if (!a.poissonProbability) return 'Statistik saknas för matchen';
    const p = a.poissonProbability;
    const lines = [`Dixon-Coles: 1=${this.formatProb(p.home)}  X=${this.formatProb(p.draw)}  2=${this.formatProb(p.away)}`];
    if (a.model) {
      lines.push(`Förväntade mål λ: ${a.model.lambdaHome.toFixed(2)} – ${a.model.lambdaAway.toFixed(2)}`);
      lines.push(`Data: ${this.sourceLabel(a.model.dataSource)} (≈${a.model.sampleSize.toFixed(0)} matcher)`);
    }
    if (a.marketProbability) {
      lines.push(this.poissonAgreement(a) === 'agree' ? '✓ Samma favorit som oddsen' : '⚠ Annan favorit än oddsen');
    }
    return lines.join('\n');
  }

  marketTooltip(a: MatchAnalysis): string {
    const o = a.model?.overround;
    return o !== null && o !== undefined
      ? `Odds utan spelbolagets marginal (${(o * 100).toFixed(1)} % borttaget med potensmetoden)`
      : 'Odds utan spelbolagets marginal';
  }

  statisticalTooltip(a: MatchAnalysis): string {
    const adj = a.claudeAdjustment;
    if (!adj) return 'Log-pool av odds och modell';
    const f = (v: number) => (v > 0 ? '+' : '') + v.toFixed(1);
    return `Log-pool av odds och modell + Claude-justering (pp): 1 ${f(adj.home)}, X ${f(adj.draw)}, 2 ${f(adj.away)}`;
  }

  hasAdjustment(a: MatchAnalysis): boolean {
    const adj = a.claudeAdjustment;
    return !!adj && Math.abs(adj.home) + Math.abs(adj.draw) + Math.abs(adj.away) > 0.05;
  }

  sourceLabel(source: string): string {
    const names: Record<string, string> = { ratings: 'lagstyrkor', xg: 'xG', goals: 'mål', season: 'säsongstabell', prior: 'ligasnitt' };
    return source.split('+').map(s => names[s] ?? s).join(' + ');
  }

  ratioClass(value: number): string {
    if (value >= 1.2) return 'pill ratio pos';
    if (value <= 0.8) return 'pill ratio neg';
    return 'pill ratio neu';
  }

  formatRatio(value: number): string {
    return value.toFixed(2) + '×';
  }

  private maxRatio(a: MatchAnalysis): number {
    return Math.max(a.valueRatio.home, a.valueRatio.draw, a.valueRatio.away);
  }

  // ---------------------------------------------------------------------------
  // Formatering
  // ---------------------------------------------------------------------------

  private maxAbsEdge(a: MatchAnalysis): number {
    return Math.max(
      Math.abs(a.valueEdge.home),
      Math.abs(a.valueEdge.draw),
      Math.abs(a.valueEdge.away)
    );
  }

  formatProb(value: number): string {
    return (value * 100).toFixed(0) + '%';
  }

  formatEdge(value: number): string {
    const sign = value > 0 ? '+' : '';
    return `${sign}${value.toFixed(1)}`;
  }

  edgeClass(value: number): string {
    if (value > 5) return 'pos';
    if (value < -5) return 'neg';
    return '';
  }

  confidenceLabel(c: string): string {
    return c === 'high' ? 'Hög' : c === 'medium' ? 'Medel' : 'Låg';
  }
}
