import { Component, OnInit, inject } from '@angular/core';
import { CurrencyPipe, DatePipe, DecimalPipe } from '@angular/common';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { MatIconModule } from '@angular/material/icon';
import { MatTooltipModule } from '@angular/material/tooltip';
import { SavedSystemService } from '../../core/services/saved-system.service';
import { OutcomeService } from '../../core/services/outcome.service';
import { SystemOverview, OverviewResponse, RowResult, AccuracyStats, SourceScore } from '../../core/models/saved-system.model';
import { Outcome } from '../../core/models/outcome.model';
import { MatchSelection } from '../../core/models/system.model';
import { GameType } from '../../core/models/draw.model';
import { GAME_OPTIONS, SegmentOption, SegmentedComponent } from '../../shared/segmented.component';

@Component({
  selector: 'app-mina-system',
  standalone: true,
  imports: [
    DatePipe,
    CurrencyPipe,
    DecimalPipe,
    MatProgressSpinnerModule,
    MatSnackBarModule,
    MatIconModule,
    MatTooltipModule,
    SegmentedComponent,
  ],
  templateUrl: './mina-system.component.html',
})
export class MinaSystemComponent implements OnInit {
  private readonly savedSystemService = inject(SavedSystemService);
  private readonly outcomeService = inject(OutcomeService);
  private readonly snackBar = inject(MatSnackBar);

  overview: OverviewResponse | null = null;
  accuracy: AccuracyStats | null = null;
  loading = false;
  fetchingRoundId: number | null = null;
  patchingSlot: { roundId: number; eventNumber: number } | null = null;
  outcomes: Record<number, Outcome> = {};
  selectedGame: GameType | 'all' = 'all';

  readonly filterOptions: SegmentOption[] = [{ value: 'all', label: 'Alla' }, ...GAME_OPTIONS];

  /** Utfällda system (id). */
  expanded = new Set<number>();

  private static readonly SOURCE_LABELS: Record<string, string> = {
    final: 'Bedömning (slutlig)',
    market: 'Odds utan marginal',
    poisson: 'Dixon-Coles-modell',
    public: 'Folket (baslinje)',
  };

  ngOnInit(): void {
    this.loadOverview();
    this.loadAccuracy();
  }

  /** Källor sorterade i fast ordning, med lägst RPS markerad. */
  get scoreRows(): { key: string; label: string; score: SourceScore; best: boolean }[] {
    const scores = this.accuracy?.sourceScores;
    if (!scores) return [];
    const keys = ['final', 'market', 'poisson', 'public'].filter(k => scores[k]?.count > 0);
    const bestRps = Math.min(...keys.map(k => scores[k].rps));
    return keys.map(k => ({
      key: k,
      label: MinaSystemComponent.SOURCE_LABELS[k] ?? k,
      score: scores[k],
      best: scores[k].rps === bestRps && keys.length > 1,
    }));
  }

  loadOverview(): void {
    this.loading = true;
    const game = this.selectedGame === 'all' ? undefined : this.selectedGame;
    this.savedSystemService.getOverview(game).subscribe({
      next: overview => {
        this.overview = overview;
        this.loading = false;
        this.loadOutcomesForClosedRounds(overview);
      },
      error: () => {
        this.loading = false;
        this.snackBar.open('Kunde inte hämta system.', 'Stäng', { duration: 5000, panelClass: ['snack-error'] });
      }
    });
  }

  private loadOutcomesForClosedRounds(overview: OverviewResponse): void {
    const closedRoundIds = [...new Set(
      overview.systems
        .filter(s => s.round.status === 'closed')
        .map(s => s.round.id)
    )];
    for (const roundId of closedRoundIds) {
      this.outcomeService.getOutcome(roundId).subscribe({
        next: outcome => { this.outcomes = { ...this.outcomes, [roundId]: outcome }; },
        error: () => {}
      });
    }
  }

  private refreshOverview(): void {
    const game = this.selectedGame === 'all' ? undefined : this.selectedGame;
    this.savedSystemService.getOverview(game).subscribe({
      next: overview => {
        this.overview = overview;
        this.loadOutcomesForClosedRounds(overview);
      },
      error: () => {}
    });
  }

  loadAccuracy(): void {
    const game = this.selectedGame === 'all' ? undefined : this.selectedGame;
    this.savedSystemService.getAccuracy(game).subscribe({
      next: accuracy => this.accuracy = accuracy,
      error: () => {}
    });
  }

  onGameFilter(game: 'all' | GameType): void {
    this.selectedGame = game;
    this.loadOverview();
    this.loadAccuracy();
  }

  fetchOutcome(roundId: number): void {
    this.fetchingRoundId = roundId;
    this.outcomeService.fetchOutcome(roundId).subscribe({
      next: outcome => {
        this.fetchingRoundId = null;
        this.outcomes = { ...this.outcomes, [roundId]: outcome };
        const hasPlaceholders = outcome.correctSigns.includes('?');
        const signs = outcome.correctSigns.join(' ');
        if (hasPlaceholders) {
          this.snackBar.open(`Partiellt resultat: ${signs} — fyll i saknade tecken manuellt.`, 'Stäng', { duration: 10000, panelClass: ['snack-warn'] });
        } else {
          this.snackBar.open(`Resultat hämtat: ${signs}`, 'Stäng', { duration: 6000 });
        }
        this.loadOverview();
      },
      error: (err) => {
        this.fetchingRoundId = null;
        const msg = err.error?.error ?? 'Kunde inte hämta resultat från Svenska Spel.';
        this.snackBar.open(msg, 'Stäng', { duration: 8000, panelClass: ['snack-error'] });
      }
    });
  }

  patchSign(roundId: number, eventNumber: number, sign: string): void {
    this.patchingSlot = { roundId, eventNumber };
    this.outcomeService.patchEventOutcome(roundId, eventNumber, sign).subscribe({
      next: outcome => {
        this.patchingSlot = null;
        this.outcomes = { ...this.outcomes, [roundId]: outcome };
        const still = outcome.correctSigns.filter(s => s === '?').length;
        if (still === 0) {
          this.snackBar.open('Alla tecken är ifyllda — systemresultat beräknade!', 'Stäng', { duration: 6000 });
          this.refreshOverview();
        } else {
          this.snackBar.open(`Tecken sparat. ${still} kvar att fylla i.`, 'Stäng', { duration: 4000 });
        }
      },
      error: (err) => {
        this.patchingSlot = null;
        const msg = err.error?.error ?? 'Kunde inte spara tecknet.';
        this.snackBar.open(msg, 'Stäng', { duration: 6000, panelClass: ['snack-error'] });
      }
    });
  }

  toggleExpanded(id: number): void {
    const next = new Set(this.expanded);
    if (!next.delete(id)) next.add(id);
    this.expanded = next;
  }

  isPatchingSlot(roundId: number, eventNumber: number): boolean {
    return this.patchingSlot?.roundId === roundId && this.patchingSlot?.eventNumber === eventNumber;
  }

  missingEventNumbers(outcome: Outcome): number[] {
    return outcome.correctSigns
      .map((s, i) => s === '?' ? i + 1 : null)
      .filter((n): n is number => n !== null);
  }

  gameLabel(game: string): string {
    return game === 'stryktipset' ? 'Stryktipset' : 'Europatipset';
  }

  correctCountLabel(count: number): string {
    return `${count} rätt`;
  }

  resultClass(count: number): string {
    if (count >= 12) return 'result-excellent';
    if (count >= 10) return 'result-good';
    if (count >= 8) return 'result-ok';
    return 'result-low';
  }

  readonly signOptions = ['1', 'X', '2'];

  /** Rätt tecken för en match, om resultatet är hämtat ('?' räknas som okänt). */
  correctSign(roundId: number, eventNumber: number): string | null {
    const sign = this.outcomes[roundId]?.correctSigns[eventNumber - 1];
    return sign && sign !== '?' ? sign : null;
  }

  /** true/false när resultatet är känt, annars null. */
  isHit(roundId: number, sel: MatchSelection): boolean | null {
    const sign = this.correctSign(roundId, sel.eventNumber);
    return sign ? sel.selectedOutcomes.includes(sign) : null;
  }

  /** "2 hel · 4 halv · 7 spikar" */
  selectionSummary(system: SystemOverview): string {
    const sel = system.selections ?? [];
    const full = sel.filter(m => m.selectedOutcomes.length === 3).length;
    const half = sel.filter(m => m.selectedOutcomes.length === 2).length;
    const single = sel.filter(m => m.selectedOutcomes.length === 1).length;
    const parts: string[] = [];
    if (full) parts.push(`${full} hel`);
    if (half) parts.push(`${half} halv`);
    if (single) parts.push(`${single} ${single === 1 ? 'spik' : 'spikar'}`);
    return parts.join(' · ');
  }

  /** Antal matcher där vi hade rätt tecken; null tills alla resultat är kända. */
  hitCount(roundId: number, system: SystemOverview): number | null {
    const results = (system.selections ?? []).map(m => this.isHit(roundId, m));
    if (results.length === 0 || results.some(r => r === null)) return null;
    return results.filter(r => r).length;
  }

  isBestRow(row: RowResult, system: SystemOverview): boolean {
    return system.result?.bestRowIndex === row.rowIndex;
  }

  groupedByRound(systems: SystemOverview[]): { roundId: number; drawNumber: string; gameType: string; roundDate: string | null; status: string; systems: SystemOverview[] }[] {
    const map = new Map<number, SystemOverview[]>();
    for (const s of systems) {
      const arr = map.get(s.round.id) ?? [];
      arr.push(s);
      map.set(s.round.id, arr);
    }
    return [...map.entries()].map(([roundId, syss]) => ({
      roundId,
      drawNumber: syss[0].round.drawNumber,
      gameType: syss[0].round.gameType,
      roundDate: syss[0].round.roundDate,
      status: syss[0].round.status,
      systems: syss,
    }));
  }
}
