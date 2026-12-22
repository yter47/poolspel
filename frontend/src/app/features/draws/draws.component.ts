import { Component, OnDestroy, OnInit, inject } from '@angular/core';
import { DatePipe, DecimalPipe } from '@angular/common';
import { Router, RouterLink } from '@angular/router';
import { Subscription } from 'rxjs';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { MatIconModule } from '@angular/material/icon';
import { MatTooltipModule } from '@angular/material/tooltip';
import { HandinService } from '../../core/services/handin.service';
import { LocalStoreService } from '../../core/services/local-store.service';
import { RoundDraftService, optimizeErrorText } from '../../core/services/round-draft.service';
import { MatchAnalysis, pick } from '../../core/models/analysis.model';
import { GameDraft, HandinRecord, KeptSystem } from '../../core/models/round-draft.model';
import { Draw, GameType } from '../../core/models/draw.model';
import { Match } from '../../core/models/match.model';
import { GAME_OPTIONS, SegmentedComponent } from '../../shared/segmented.component';
import { DraftStatusComponent } from '../../shared/draft-status.component';
import { ago, countdown } from '../../shared/time-text';

type Sign = '1' | 'X' | '2';
/** 377 = tecknen att spela, 378 = chanserna bakom, 379 = odds och folkets spel. */
type View = 377 | 378 | 379;
const VIEW_KEY = 'poolspel.vy';

interface Bar { sign: Sign; chance: number; people: number; played: boolean; under: boolean }
interface TvRow { match: Match; bars: Bar[]; hasChances: boolean; analysis?: MatchAnalysis; locked: boolean }

/** Servern cachar Svenska Spel i 5 min, så äldre än så är värt att hämta om. */
const StaleAfterMs = 5 * 60_000;

@Component({
  selector: 'app-draws',
  standalone: true,
  imports: [
    DatePipe,
    DecimalPipe,
    RouterLink,
    DraftStatusComponent,
    MatProgressSpinnerModule,
    MatSnackBarModule,
    MatIconModule,
    MatTooltipModule,
    SegmentedComponent,
  ],
  templateUrl: './draws.component.html',
  styleUrl: './draws.component.scss',
})
export class DrawsComponent implements OnInit, OnDestroy {
  readonly drafts = inject(RoundDraftService);
  private readonly handin = inject(HandinService);
  private readonly store = inject(LocalStoreService);
  private readonly router = inject(Router);
  private readonly snackBar = inject(MatSnackBar);

  readonly gameOptions = GAME_OPTIONS;
  readonly signs: Sign[] = ['1', 'X', '2'];

  readonly views: { nr: View; label: string }[] = [
    { nr: 377, label: 'Spela' }, { nr: 378, label: 'Varför' }, { nr: 379, label: 'Odds' },
  ];
  view: View = this.storedView();
  /** Matchen som är utfälld på 378. */
  open: number | null = null;

  selectedGame: GameType = this.drafts.selectedGame;
  draw: Draw | null = null;
  loading = false;
  /** Satt när Svenska Spel inte har någon öppen omgång för spelet. */
  noDrawMessage: string | null = null;
  /** När appen senast fick svar från servern (som i sin tur cachar Svenska Spel i 5 min). */
  fetchedAt: Date | null = null;

  /** Uppdateras varje halvminut så att nedräkningen lever. */
  now = Date.now();
  private request?: Subscription;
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
    this.drafts.selectedGame = game;
    this.open = null;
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
    // Ett svar för det förra spelet får inte skriva över det nya
    this.request?.unsubscribe();
    this.request = this.drafts.check(this.selectedGame).subscribe({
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

  setView(view: View): void {
    this.view = view;
    this.store.write(VIEW_KEY, view);
  }

  private storedView(): View {
    const kept = this.store.read(VIEW_KEY);
    return kept === 378 || kept === 379 ? kept : 377;
  }

  get draft(): GameDraft {
    return this.drafts.of(this.selectedGame);
  }

  /** Systemet för den visade omgången. */
  get system(): KeptSystem | null {
    const { system } = this.draft;
    return system && system.round.drawNumber === this.draw?.drawNumber ? system : null;
  }

  get handinRecord(): HandinRecord | undefined {
    return this.system ? this.handin.findDraft(this.system) : undefined;
  }

  /** Bedömningen när den finns, annars oddsen. */
  get rows(): TvRow[] {
    const analyses = this.system?.analyses.length ? this.system.analyses : this.draft.analysis?.analyses ?? [];
    return this.matches.map(match => {
      const analysis = analyses.find(a => a.eventNumber === match.eventNumber);
      const selection = this.system?.suggestion.selections.find(s => s.eventNumber === match.eventNumber);
      const bars = this.signs.map(sign => {
        const chance = analysis ? pick(analysis.statisticalProbability, sign) * 100 : this.impliedOf(match, sign);
        const people = analysis ? pick(analysis.publicDistribution, sign) * 100 : this.publicOf(match, sign);
        return { sign, chance, people, played: !!selection?.selectedOutcomes.includes(sign), under: isUnderplayed(chance, people) };
      });
      return { match, bars, analysis, hasChances: bars.some(b => b.chance > 0), locked: !!selection?.isLocked };
    });
  }

  signsText(row: TvRow): string {
    return row.bars.filter(b => b.played).map(b => b.sign).join(' ');
  }

  barsText(row: TvRow): string {
    const played = this.signsText(row);
    return `${row.match.eventNumber}. ${row.match.homeTeam} – ${row.match.awayTeam}. `
      + row.bars.map(b => `${b.sign}: ${b.chance.toFixed(0)} procent${b.under ? ', underskattat av folket' : ''}`).join('. ')
      + (played ? `. Spela ${played}` : '');
  }

  /** Långa lagnamn får två rader, så att inget lag klipps bort. */
  isLong(m: Match): boolean {
    return m.homeTeam.length + m.awayTeam.length > 19;
  }

  /** Bygger ett system med valen från System-sidan. */
  suggest(): void {
    this.drafts.optimize(this.selectedGame).subscribe({
      error: err => this.snackBar.open(optimizeErrorText(err), 'Stäng', { duration: 8000, panelClass: ['snack-error'] }),
    });
  }

  startHandin(): void {
    if (!this.system || !this.draw) return;
    this.router.navigate(['/lamna-in', this.handin.startDraft(this.system, this.draw.closeTime)]);
  }

  get gameLabel(): string {
    return this.selectedGame === 'stryktipset' ? 'Stryktipset' : 'Europatipset';
  }

  get matches(): Match[] {
    return this.draw?.matches ?? [];
  }

  get fetchedAgo(): string {
    return this.fetchedAt ? ago(this.fetchedAt.getTime(), this.now) : '';
  }

  get isClosed(): boolean {
    return !!this.draw && new Date(this.draw.closeTime).getTime() <= this.now;
  }

  get countdown(): string {
    return this.draw ? countdown(this.draw.closeTime, this.now) : '';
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
    return isUnderplayed(this.impliedOf(m, s), this.publicOf(m, s));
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

/** Chansen är minst 25 % större än folkets andel. Båda i procent. */
function isUnderplayed(chance: number, people: number): boolean {
  return people > 0 && chance >= 8 && chance / people >= 1.25;
}
