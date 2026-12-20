import { Component, OnDestroy, OnInit, inject } from '@angular/core';
import { DatePipe } from '@angular/common';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { MatIconModule } from '@angular/material/icon';
import { MatTooltipModule } from '@angular/material/tooltip';
import { DrawService } from '../../core/services/draw.service';
import { Draw, GameType } from '../../core/models/draw.model';
import { Match } from '../../core/models/match.model';
import { GAME_OPTIONS, SegmentedComponent } from '../../shared/segmented.component';

type Sign = '1' | 'X' | '2';

/** Servern cachar Svenska Spel i 5 min, så äldre än så är värt att hämta om. */
const StaleAfterMs = 5 * 60_000;

@Component({
  selector: 'app-draws',
  standalone: true,
  imports: [
    DatePipe,
    MatProgressSpinnerModule,
    MatSnackBarModule,
    MatIconModule,
    MatTooltipModule,
    SegmentedComponent,
  ],
  templateUrl: './draws.component.html',
})
export class DrawsComponent implements OnInit, OnDestroy {
  private readonly drawService = inject(DrawService);
  private readonly snackBar = inject(MatSnackBar);

  readonly gameOptions = GAME_OPTIONS;
  readonly signs: Sign[] = ['1', 'X', '2'];

  selectedGame: GameType = 'stryktipset';
  draw: Draw | null = null;
  loading = false;
  /** Satt när Svenska Spel inte har någon öppen omgång för spelet. */
  noDrawMessage: string | null = null;
  /** När appen senast fick svar från servern (som i sin tur cachar Svenska Spel i 5 min). */
  fetchedAt: Date | null = null;

  /** Uppdateras varje halvminut så att nedräkningen lever. */
  now = Date.now();
  private timer?: ReturnType<typeof setInterval>;

  /** Hämta på nytt när appen öppnas igen från hemskärmen och siffrorna är gamla. */
  private readonly onVisible = () => {
    if (document.visibilityState !== 'visible') return;
    this.now = Date.now();
    if (!this.loading && this.fetchedAt && this.now - this.fetchedAt.getTime() > StaleAfterMs) {
      this.refresh();
    }
  };

  ngOnInit(): void {
    this.loadDraw();
    this.timer = setInterval(() => (this.now = Date.now()), 30_000);
    document.addEventListener('visibilitychange', this.onVisible);
  }

  ngOnDestroy(): void {
    clearInterval(this.timer);
    document.removeEventListener('visibilitychange', this.onVisible);
  }

  onGameChange(game: GameType): void {
    this.selectedGame = game;
    this.loadDraw();
  }

  /** Hämtar om odds och folkets spel men låter nuvarande siffror ligga kvar under tiden. */
  refresh(): void {
    this.loadDraw(true);
  }

  loadDraw(keepCurrent = false): void {
    this.loading = true;
    if (!keepCurrent) {
      this.draw = null;
      this.fetchedAt = null;
    }

    this.noDrawMessage = null;
    this.drawService.getCurrentDraw(this.selectedGame).subscribe({
      next: (draw) => {
        this.draw = draw;
        this.fetchedAt = new Date();
        this.now = Date.now();
        this.loading = false;
      },
      error: (err) => {
        this.loading = false;
        if (err.status === 404) {
          // Ingen omgång öppen just nu – normalt mellan omgångar, inget fel
          this.draw = null;
          this.noDrawMessage = typeof err.error === 'string' ? err.error : 'Ingen öppen omgång just nu – nästa öppnar snart.';
          return;
        }
        console.error('Fel vid hämtning av omgång:', err);
        this.snackBar.open(
          'Kunde inte hämta omgångsdata. Kontrollera att backend körs och försök igen.',
          'Stäng',
          { duration: 6000, panelClass: ['snack-error'] }
        );
      },
    });
  }

  get gameLabel(): string {
    return this.selectedGame === 'stryktipset' ? 'Stryktipset' : 'Europatipset';
  }

  get matches(): Match[] {
    return this.draw?.matches ?? [];
  }

  /** "nyss", "4 min sedan", "2 h sedan". */
  get fetchedAgo(): string {
    if (!this.fetchedAt) return '';
    const min = Math.floor((this.now - this.fetchedAt.getTime()) / 60_000);
    if (min < 1) return 'nyss';
    if (min < 60) return `${min} min sedan`;
    return `${Math.floor(min / 60)} h sedan`;
  }

  get isClosed(): boolean {
    return !!this.draw && new Date(this.draw.closeTime).getTime() <= this.now;
  }

  /** "Stänger om 1 d 4 h", "Stänger om 2 h 15 min" eller "Stängd". */
  get countdown(): string {
    if (!this.draw) return '';
    const ms = new Date(this.draw.closeTime).getTime() - this.now;
    if (ms <= 0) return 'Stängd';
    const min = Math.floor(ms / 60_000);
    const d = Math.floor(min / 1440);
    const h = Math.floor((min % 1440) / 60);
    const m = min % 60;
    if (d > 0) return `Stänger om ${d} d ${h} h`;
    if (h > 0) return `Stänger om ${h} h ${m} min`;
    return `Stänger om ${m} min`;
  }

  oddsOf(m: Match, s: Sign): number {
    return s === '1' ? m.odds.home : s === 'X' ? m.odds.draw : m.odds.away;
  }

  /** Folkets andel i procent (0–100). */
  publicOf(m: Match, s: Sign): number {
    const d = m.distribution;
    if (!d) return 0;
    return s === '1' ? d.home : s === 'X' ? d.draw : d.away;
  }

  /** Oddsens sannolikhet (enkel normalisering) i procent. */
  impliedOf(m: Match, s: Sign): number {
    const inv = [m.odds.home, m.odds.draw, m.odds.away].map(o => (o > 0 ? 1 / o : 0));
    const sum = inv.reduce((a, b) => a + b, 0);
    if (sum <= 0) return 0;
    const idx = s === '1' ? 0 : s === 'X' ? 1 : 2;
    return (inv[idx] / sum) * 100;
  }

  /** Underspelat: oddsen ger minst 25 % mer än folkets andel. */
  isUnder(m: Match, s: Sign): boolean {
    const pub = this.publicOf(m, s);
    const imp = this.impliedOf(m, s);
    return pub > 0 && imp >= 8 && imp / pub >= 1.25;
  }

  signTooltip(m: Match, s: Sign): string {
    const imp = this.impliedOf(m, s);
    const pub = this.publicOf(m, s);
    if (!imp || !pub) return '';
    return `Oddsen: ${imp.toFixed(0)} %  ·  Folket: ${pub.toFixed(0)} %`;
  }

  formatOdds(value: number): string {
    return value > 0 ? value.toFixed(2) : '–';
  }

  formatPercent(value: number | null | undefined): string {
    if (!value) return '–';
    return value.toFixed(0) + ' %';
  }

  formatSek(value: number | null | undefined): string {
    if (!value || value <= 0) return '–';
    return new Intl.NumberFormat('sv-SE', { style: 'currency', currency: 'SEK', maximumFractionDigits: 0 }).format(value);
  }
}
