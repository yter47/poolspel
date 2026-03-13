import { Component, OnInit, inject } from '@angular/core';
import { CommonModule, DatePipe, DecimalPipe, CurrencyPipe } from '@angular/common';
import { MatCardModule } from '@angular/material/card';
import { MatTableModule } from '@angular/material/table';
import { MatButtonToggleModule } from '@angular/material/button-toggle';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { MatChipsModule } from '@angular/material/chips';
import { MatIconModule } from '@angular/material/icon';
import { FormsModule } from '@angular/forms';
import { DrawService } from '../../core/services/draw.service';
import { Draw, GameType } from '../../core/models/draw.model';
import { Match } from '../../core/models/match.model';

/** Kolumner som visas i matchtabellen */
const TABLE_COLUMNS = ['event', 'match', 'startTime', 'odds1', 'oddsX', 'odds2', 'dist1', 'distX', 'dist2'];

@Component({
  selector: 'app-draws',
  standalone: true,
  imports: [
    CommonModule,
    FormsModule,
    DatePipe,
    DecimalPipe,
    CurrencyPipe,
    MatCardModule,
    MatTableModule,
    MatButtonToggleModule,
    MatProgressSpinnerModule,
    MatSnackBarModule,
    MatChipsModule,
    MatIconModule,
  ],
  templateUrl: './draws.component.html',
})
export class DrawsComponent implements OnInit {
  private readonly drawService = inject(DrawService);
  private readonly snackBar = inject(MatSnackBar);

  /** Valt spel */
  selectedGame: GameType = 'stryktipset';

  /** Aktuell omgång */
  draw: Draw | null = null;

  /** Laddningstillstånd */
  loading = false;

  /** Kolumner för MatTable */
  readonly displayedColumns = TABLE_COLUMNS;

  ngOnInit(): void {
    this.loadDraw();
  }

  /** Anropas när användaren byter spel med toggle-knapparna */
  onGameChange(game: GameType): void {
    this.selectedGame = game;
    this.loadDraw();
  }

  /** Hämtar aktuell omgång från backend */
  loadDraw(): void {
    this.loading = true;
    this.draw = null;

    this.drawService.getCurrentDraw(this.selectedGame).subscribe({
      next: (draw) => {
        this.draw = draw;
        this.loading = false;
      },
      error: (err) => {
        this.loading = false;
        console.error('Fel vid hämtning av omgång:', err);
        this.snackBar.open(
          'Kunde inte hämta omgångsdata. Kontrollera att backend körs och försök igen.',
          'Stäng',
          { duration: 6000, panelClass: ['snack-error'] }
        );
      },
    });
  }

  /** Hjälpmetod: formatera odds (0 visas som –) */
  formatOdds(value: number): string {
    return value > 0 ? value.toFixed(2) : '–';
  }

  /** Hjälpmetod: formatera procent (0 visas som –) */
  formatPercent(value: number | null | undefined): string {
    if (!value) return '–';
    return value.toFixed(1) + ' %';
  }

  /** Hjälpmetod: formatera jackpot i SEK */
  formatJackpot(value: number): string {
    if (value <= 0) return '–';
    return new Intl.NumberFormat('sv-SE', { style: 'currency', currency: 'SEK', maximumFractionDigits: 0 }).format(value);
  }

  /** Spaltitel för displayedGame */
  get gameLabel(): string {
    return this.selectedGame === 'stryktipset' ? 'Stryktipset' : 'Europatipset';
  }

  /** Typade matcher för template */
  get matches(): Match[] {
    return this.draw?.matches ?? [];
  }
}
