import { Component, inject } from '@angular/core';
import { CommonModule } from '@angular/common';
import { MatCardModule } from '@angular/material/card';
import { MatButtonModule } from '@angular/material/button';
import { MatButtonToggleModule } from '@angular/material/button-toggle';
import { MatSliderModule } from '@angular/material/slider';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { MatIconModule } from '@angular/material/icon';
import { MatListModule } from '@angular/material/list';
import { MatDividerModule } from '@angular/material/divider';
import { MatChipsModule } from '@angular/material/chips';
import { FormsModule } from '@angular/forms';
import { SystemService } from '../../core/services/system.service';
import { SystemSuggestion, MatchSelection } from '../../core/models/system.model';
import { GameType } from '../../core/models/draw.model';

@Component({
  selector: 'app-system',
  standalone: true,
  imports: [
    CommonModule,
    FormsModule,
    MatCardModule,
    MatButtonModule,
    MatButtonToggleModule,
    MatSliderModule,
    MatProgressSpinnerModule,
    MatSnackBarModule,
    MatIconModule,
    MatListModule,
    MatDividerModule,
    MatChipsModule,
  ],
  templateUrl: './system.component.html',
})
export class SystemComponent {
  private readonly systemService = inject(SystemService);
  private readonly snackBar = inject(MatSnackBar);

  selectedGame: GameType = 'stryktipset';
  maxRows = 96;
  suggestion: SystemSuggestion | null = null;
  loading = false;

  readonly rowOptions = [8, 16, 32, 48, 64, 96, 128, 192, 256];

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

  onGameChange(game: GameType): void {
    this.selectedGame = game;
    this.suggestion = null;
  }

  optimize(): void {
    this.loading = true;
    this.suggestion = null;

    this.systemService.optimizeSystem(this.selectedGame, this.maxRows).subscribe({
      next: (suggestion) => {
        this.suggestion = suggestion;
        this.loading = false;
        this.snackBar.open(
          `System optimerat – ${suggestion.totalRows} rader`,
          'Stäng',
          { duration: 4000 }
        );
      },
      error: (err) => {
        this.loading = false;
        const msg = err.status === 504
          ? 'Optimeringen tog för lång tid – försök igen'
          : 'Kunde inte optimera systemet.';
        this.snackBar.open(msg, 'Stäng', { duration: 8000, panelClass: ['snack-error'] });
        console.error('Systemfel:', err);
      }
    });
  }

  outcomeLabel(outcomes: string[]): string {
    return outcomes.join(' / ');
  }

  formatKelly(value: number): string {
    const pct = (value * 100).toFixed(1);
    return value > 0 ? `+${pct}%` : `${pct}%`;
  }
}
