import { Component, OnInit, inject } from '@angular/core';
import { CurrencyPipe, DatePipe, DecimalPipe } from '@angular/common';
import { Router } from '@angular/router';
import { Subscription } from 'rxjs';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { MatIconModule } from '@angular/material/icon';
import { MatTooltipModule } from '@angular/material/tooltip';
import { SavedSystemService } from '../../core/services/saved-system.service';
import { HandinService } from '../../core/services/handin.service';
import { LiveService } from '../../core/services/live.service';
import { OutcomeService } from '../../core/services/outcome.service';
import { SavedSystem, SystemOverview, OverviewResponse, RowResult, AccuracyStats, SourceScore } from '../../core/models/saved-system.model';
import { Outcome } from '../../core/models/outcome.model';
import { MatchSelection } from '../../core/models/system.model';
import { GameType } from '../../core/models/draw.model';
import { SystemManualComponent } from './system-manual.component';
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
    SystemManualComponent,
  ],
  templateUrl: './mina-system.component.html',
})
export class MinaSystemComponent implements OnInit {
  private readonly savedSystemService = inject(SavedSystemService);
  private readonly outcomeService = inject(OutcomeService);
  private readonly handin = inject(HandinService);
  private readonly live = inject(LiveService);
  private readonly router = inject(Router);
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

  /** Spelad-markeringar som håller på att sparas: system-id → nytt värde. */
  private pendingPlayed = new Map<number, boolean>();
  private overviewRequest?: Subscription;
  /** Spelet som den visade översikten gäller (filtret kan ha hunnit ändras). */
  private overviewGame: GameType | 'all' = 'all';

  private static readonly SEK = new Intl.NumberFormat('sv-SE', {
    style: 'currency', currency: 'SEK', maximumFractionDigits: 0,
  });
  private static readonly SEK_SIGNED = new Intl.NumberFormat('sv-SE', {
    style: 'currency', currency: 'SEK', maximumFractionDigits: 0, signDisplay: 'exceptZero',
  });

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
    this.requestOverview('Kunde inte hämta system.');
  }

  /** Hämtar översikten. Ett nytt anrop ersätter ett pågående, så att ett gammalt svar aldrig skriver över ett nyare. */
  private requestOverview(errorMessage: string): void {
    const selected = this.selectedGame;
    this.overviewRequest?.unsubscribe();
    this.overviewRequest = this.savedSystemService.getOverview(selected === 'all' ? undefined : selected).subscribe({
      next: overview => {
        this.overview = overview;
        this.overviewGame = selected;
        this.loading = false;
        this.loadOutcomesForClosedRounds(overview);
      },
      error: () => {
        this.loading = false;
        this.snackBar.open(errorMessage, 'Stäng', { duration: 5000, panelClass: ['snack-error'] });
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

  /** Uppdaterar siffrorna utan att listan byts mot en laddningssnurra. */
  private refreshOverview(): void {
    this.requestOverview('Sparat, men summorna kunde inte uppdateras. Ladda om sidan.');
  }

  onManualSaved(system: SavedSystem): void {
    this.snackBar.open(`"${system.name}" är sparat och markerat som spelat.`, 'Stäng', { duration: 5000 });
    this.expanded = new Set(this.expanded).add(system.id);
    // Annars syns inte systemet om filtret står på det andra spelet
    this.onGameFilter('all');
    this.live.refresh();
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
          const amounts = this.hasAllAmounts(roundId) ? '' : ' Alla utdelningsbelopp finns inte hos Svenska Spel just nu.';
          this.snackBar.open(`Resultat hämtat: ${signs}.${amounts}`, 'Stäng', { duration: amounts ? 10000 : 6000 });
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

  // --- Facit i kronor ---------------------------------------------------

  isPlayed(system: SystemOverview): boolean {
    return this.pendingPlayed.get(system.id) ?? system.isPlayed;
  }

  isSavingPlayed(system: SystemOverview): boolean {
    return this.pendingPlayed.has(system.id);
  }

  togglePlayed(system: SystemOverview): void {
    const id = system.id;
    if (this.pendingPlayed.has(id)) return;
    const played = !system.isPlayed;
    this.pendingPlayed.set(id, played);
    this.savedSystemService.setPlayed(id, played).subscribe({
      next: () => {
        // Översikten kan ha laddats om under tiden, så leta upp systemet på nytt
        const current = this.overview?.systems.find(s => s.id === id);
        if (current) current.isPlayed = played;
        this.pendingPlayed.delete(id);
        this.handin.playedChanged(id, played);
        this.refreshOverview();
        this.live.refresh();
      },
      error: () => {
        const current = this.overview?.systems.find(s => s.id === id);
        if (current) current.isPlayed = !played;
        this.pendingPlayed.delete(id);
        this.snackBar.open(
          `Kunde inte spara. "${system.name}" är fortfarande markerat som ${played ? 'ej spelat' : 'spelat'}.`,
          'Stäng', { duration: 8000, panelClass: ['snack-error'] });
      }
    });
  }

  // --- Inlämning ---------------------------------------------------------

  canHandIn(system: SystemOverview): boolean {
    const { status, roundDate } = system.round;
    return !this.isPlayed(system) && system.selections.length > 0
      && status !== 'closed' && !(roundDate && this.hasPassed(roundDate));
  }

  /** "Mata in" eller hur långt en påbörjad inmatning har kommit. */
  handinLabel(system: SystemOverview): string {
    const record = this.handin.findSaved(system.id);
    return record ? `Fortsätt, ${record.ticked.length} av ${record.selections.length}` : 'Mata in';
  }

  /** Kupongen finns på livesidan: matcherna pågår eller blev nyss klara. */
  isLive(system: SystemOverview): boolean {
    return this.isPlayed(system) && this.live.coupons.some(c => c.systemId === system.id);
  }

  openLive(): void {
    this.router.navigate(['/live']);
  }

  startHandin(system: SystemOverview): void {
    this.router.navigate(['/lamna-in', this.handin.startSaved(system)]);
  }

  /** Spelade system utan känd utdelning, delade efter orsak. De ingår inte i summorna. */
  leftOut(systems: SystemOverview[]): { unsettled: SystemOverview[]; noResult: SystemOverview[]; unknown: SystemOverview[] } {
    const open = systems.filter(s => s.isPlayed && s.payoutSek === null);
    return {
      unsettled: open.filter(s => !s.result && s.round.status !== 'closed'),
      noResult: open.filter(s => !s.result && s.round.status === 'closed'),
      unknown: open.filter(s => s.result),
    };
  }

  costOf(systems: SystemOverview[]): number {
    return systems.reduce((sum, s) => sum + s.costSek, 0);
  }

  get overviewGameLabel(): string {
    return this.overviewGame === 'all' ? 'alla spel' : this.gameLabel(this.overviewGame);
  }

  sek(value: number): string {
    return MinaSystemComponent.SEK.format(value);
  }

  /** Med plus- eller minustecken: "+1 048 kr", "−192 kr", "0 kr". */
  signedSek(value: number): string {
    return MinaSystemComponent.SEK_SIGNED.format(value);
  }

  netWord(net: number): string {
    return net > 0 ? 'vinst' : net < 0 ? 'förlust' : 'varken vinst eller förlust';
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

  hasUnknownPayout(systems: SystemOverview[]): boolean {
    return systems.some(s => s.result && s.payoutSek === null);
  }

  /** Alla fyra vinstgrupper (10–13 rätt) har belopp, så en ny hämtning tillför inget. */
  hasAllAmounts(roundId: number): boolean {
    return (this.outcomes[roundId]?.prizeDistribution.length ?? 0) >= 4;
  }

  hasMissingSigns(roundId: number): boolean {
    return this.outcomes[roundId]?.correctSigns.includes('?') ?? false;
  }

  hasPassed(date: string): boolean {
    return new Date(date).getTime() <= Date.now();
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

  groupedByRound(systems: SystemOverview[]): { roundId: number; drawNumber: string; gameType: string; roundDate: string | null; status: string; settled: boolean; systems: SystemOverview[] }[] {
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
      settled: syss.some(s => s.result !== null),
      systems: syss,
    }));
  }
}
