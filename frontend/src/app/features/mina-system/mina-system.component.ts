import { Component, OnInit, inject } from '@angular/core';
import { CommonModule, CurrencyPipe, DatePipe, DecimalPipe } from '@angular/common';
import { MatCardModule } from '@angular/material/card';
import { MatButtonModule } from '@angular/material/button';
import { MatButtonToggleModule } from '@angular/material/button-toggle';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { MatIconModule } from '@angular/material/icon';
import { MatChipsModule } from '@angular/material/chips';
import { MatExpansionModule } from '@angular/material/expansion';
import { MatDividerModule } from '@angular/material/divider';
import { MatTooltipModule } from '@angular/material/tooltip';
import { SavedSystemService } from '../../core/services/saved-system.service';
import { OutcomeService } from '../../core/services/outcome.service';
import { SystemOverview, OverviewResponse, RowResult, AccuracyStats, SourceScore } from '../../core/models/saved-system.model';
import { Outcome } from '../../core/models/outcome.model';
import { GameType } from '../../core/models/draw.model';

@Component({
  selector: 'app-mina-system',
  standalone: true,
  imports: [
    CommonModule,
    DatePipe,
    CurrencyPipe,
    DecimalPipe,
    MatCardModule,
    MatButtonModule,
    MatButtonToggleModule,
    MatProgressSpinnerModule,
    MatSnackBarModule,
    MatIconModule,
    MatChipsModule,
    MatExpansionModule,
    MatDividerModule,
    MatTooltipModule,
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
