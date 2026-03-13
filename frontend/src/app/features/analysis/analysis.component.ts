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
import { AnalysisService } from '../../core/services/analysis.service';
import { MatchAnalysis } from '../../core/models/analysis.model';
import { GameType } from '../../core/models/draw.model';

@Component({
  selector: 'app-analysis',
  standalone: true,
  imports: [
    CommonModule,
    DatePipe,
    MatCardModule,
    MatTableModule,
    MatButtonModule,
    MatButtonToggleModule,
    MatProgressSpinnerModule,
    MatSnackBarModule,
    MatIconModule,
    MatTooltipModule,
    MatChipsModule,
  ],
  templateUrl: './analysis.component.html',
})
export class AnalysisComponent {
  private readonly analysisService = inject(AnalysisService);
  private readonly snackBar = inject(MatSnackBar);

  selectedGame: GameType = 'stryktipset';
  analyses: MatchAnalysis[] = [];
  loading = false;

  readonly displayedColumns = [
    'event', 'match', 'public', 'statistical', 'valueEdge',
    'recommendation', 'confidence', 'reasoning'
  ];

  get gameLabel(): string {
    return this.selectedGame === 'stryktipset' ? 'Stryktipset' : 'Europatipset';
  }

  onGameChange(game: GameType): void {
    this.selectedGame = game;
    this.analyses = [];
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
