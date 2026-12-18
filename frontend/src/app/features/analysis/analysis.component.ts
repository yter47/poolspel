import { Component, inject } from '@angular/core';
import { CommonModule, DatePipe } from '@angular/common';
import { MatCardModule } from '@angular/material/card';
import { MatTableModule } from '@angular/material/table';
import { MatButtonModule } from '@angular/material/button';
import { MatButtonToggleModule } from '@angular/material/button-toggle';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { MatIconModule } from '@angular/material/icon';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatChipsModule } from '@angular/material/chips';
import { MatSliderModule } from '@angular/material/slider';
import { FormsModule } from '@angular/forms';
import { AnalysisService } from '../../core/services/analysis.service';
import { MatchAnalysis, Probability } from '../../core/models/analysis.model';
import { GameType } from '../../core/models/draw.model';

type SortColumn = 'edge' | 'value' | 'confidence' | null;
type SortDir = 'asc' | 'desc';
type ConfidenceFilter = 'all' | 'high' | 'medium' | 'low';

const CONFIDENCE_ORDER: Record<string, number> = { high: 3, medium: 2, low: 1 };

@Component({
  selector: 'app-analysis',
  standalone: true,
  imports: [
    CommonModule,
    DatePipe,
    FormsModule,
    MatCardModule,
    MatTableModule,
    MatButtonModule,
    MatButtonToggleModule,
    MatProgressSpinnerModule,
    MatSnackBarModule,
    MatIconModule,
    MatTooltipModule,
    MatChipsModule,
    MatSliderModule,
  ],
  templateUrl: './analysis.component.html',
})
export class AnalysisComponent {
  private readonly analysisService = inject(AnalysisService);
  private readonly snackBar = inject(MatSnackBar);

  selectedGame: GameType = 'stryktipset';
  analyses: MatchAnalysis[] = [];
  loading = false;

  // Sortering
  sortColumn: SortColumn = null;
  sortDir: SortDir = 'desc';

  // Filtrering
  minEdge = 0;
  confidenceFilter: ConfidenceFilter = 'all';

  readonly displayedColumns = [
    'event', 'match', 'public', 'market', 'poisson', 'statistical', 'valueRatio', 'valueEdge',
    'recommendation', 'confidence', 'reasoning'
  ];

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

  toggleSort(col: SortColumn): void {
    if (this.sortColumn === col) {
      this.sortDir = this.sortDir === 'desc' ? 'asc' : 'desc';
    } else {
      this.sortColumn = col;
      this.sortDir = 'desc';
    }
  }

  sortIcon(col: SortColumn): string {
    if (this.sortColumn !== col) return 'unfold_more';
    return this.sortDir === 'desc' ? 'arrow_downward' : 'arrow_upward';
  }

  resetFilters(): void {
    this.minEdge = 0;
    this.confidenceFilter = 'all';
    this.sortColumn = null;
  }

  onGameChange(game: GameType): void {
    this.selectedGame = game;
    this.analyses = [];
    this.resetFilters();
  }

  analyze(): void {
    this.loading = true;
    this.analyses = [];

    this.analysisService.analyzeDrawWithStats(this.selectedGame).subscribe({
      next: (analyses) => {
        this.analyses = analyses;
        this.loading = false;
        this.snackBar.open(`Analys klar – ${analyses.length} matcher analyserade`, 'Stäng', { duration: 4000 });
      },
      error: (err) => {
        this.loading = false;
        const msg = err.status === 504
          ? 'Analysen tog för lång tid – försök igen'
          : 'Kunde inte genomföra analysen. Kontrollera att backend körs.';
        this.snackBar.open(msg, 'Stäng', { duration: 8000, panelClass: ['snack-error'] });
        console.error('Analysfel:', err);
      }
    });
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
    const names: Record<string, string> = { xg: 'xG', goals: 'mål', season: 'säsongstabell', prior: 'ligasnitt' };
    return source.split('+').map(s => names[s] ?? s).join(' + ');
  }

  ratioClass(value: number): string {
    if (value >= 1.2) return 'value-positive';
    if (value <= 0.8) return 'value-negative';
    return 'value-neutral';
  }

  formatRatio(value: number): string {
    return value.toFixed(2);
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
    return (value * 100).toFixed(1) + '%';
  }

  formatEdge(value: number): string {
    const sign = value > 0 ? '+' : '';
    return `${sign}${value.toFixed(1)}`;
  }

  edgeClass(value: number): string {
    if (value > 5) return 'edge-positive';
    if (value < -5) return 'edge-negative';
    return 'edge-neutral';
  }

  confidenceLabel(c: string): string {
    return c === 'high' ? 'Hög' : c === 'medium' ? 'Medel' : 'Låg';
  }

  confidenceColor(c: string): 'primary' | 'accent' | 'warn' {
    return c === 'high' ? 'primary' : c === 'medium' ? 'accent' : 'warn';
  }
}
