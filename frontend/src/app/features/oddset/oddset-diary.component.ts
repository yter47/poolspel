import { Component, HostListener, OnInit, inject } from '@angular/core';
import { DatePipe, NgTemplateOutlet } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { Observable, Subscription } from 'rxjs';
import { DiaryBet, DiaryLeg, LegResult, OddsetDiary } from '../../core/models/oddset-diary.model';
import { bookmakerLabel } from '../../core/services/bookmaker';
import { sizeLabel } from '../../core/services/oddset-coupon';
import { LiveService } from '../../core/services/live.service';
import { OddsetDiaryService, parseDecimal } from '../../core/services/oddset-diary.service';
import { BookmakerFieldComponent } from './bookmaker-field.component';
import { OddsetManualComponent } from './oddset-manual.component';
import { OddsetNavComponent } from './oddset-nav.component';

const SETTLED_PAGE = 20;

interface EditState {
  id: number;
  bookmaker: string;
  stake: string;
  sizes: Set<number>;
  odds: Record<number, string>;
  /** Visar frågan innan ändringen sparas. */
  confirm: { stake: number; odds: { id: number; odds: number }[] } | null;
  error: string | null;
}

@Component({
  selector: 'app-oddset-diary',
  standalone: true,
  imports: [
    DatePipe, NgTemplateOutlet, FormsModule, MatIconModule, MatProgressSpinnerModule, MatSnackBarModule, OddsetNavComponent,
    BookmakerFieldComponent, OddsetManualComponent,
  ],
  templateUrl: './oddset-diary.component.html',
  styleUrl: './oddset-diary.component.scss',
})
export class OddsetDiaryComponent implements OnInit {
  private readonly service = inject(OddsetDiaryService);
  private readonly snackBar = inject(MatSnackBar);
  private readonly live = inject(LiveService);

  diary: OddsetDiary | null = null;
  loading = false;
  failed = false;
  /** Kupong där något sparas just nu. */
  busyId: number | null = null;
  editing: EditState | null = null;
  deletingId: number | null = null;
  /** Kuponger där resultatknapparna är framme även för avgjorda och ej startade spel. */
  readonly correcting = new Set<number>();
  /** Avgjorda kuponger som är utfällda. */
  readonly expanded = new Set<number>();
  settledShown = SETTLED_PAGE;
  private request?: Subscription;

  readonly sizeLabel = sizeLabel;
  readonly bookmakerLabel = bookmakerLabel;

  ngOnInit(): void {
    this.load();
  }

  /** Priser och resultat kan ha ändrats medan appen låg i bakgrunden. */
  @HostListener('document:visibilitychange')
  onVisible(): void {
    if (document.visibilityState === 'visible') this.load();
  }

  load(): void {
    this.request?.unsubscribe();
    this.loading = true;
    this.request = this.service.get().subscribe({
      next: d => {
        this.diary = d;
        this.loading = false;
        this.failed = false;
      },
      error: () => {
        this.loading = false;
        this.failed = true;
      },
    });
  }

  isManual(b: DiaryBet): boolean {
    return b.legs.some(l => l.kind === 'manual');
  }

  /** Visar den nya kupongen utfälld, även om den redan är avgjord. */
  added(b: DiaryBet): void {
    this.expanded.add(b.id);
    this.snackBar.open('Kupongen är sparad i speldagboken.', 'Stäng', { duration: 4000 });
    this.load();
  }

  get open(): DiaryBet[] {
    return this.diary?.bets.filter(b => !b.settled) ?? [];
  }

  get settled(): DiaryBet[] {
    return this.diary?.bets.filter(b => b.settled) ?? [];
  }

  isOpen(b: DiaryBet): boolean {
    return !b.settled || this.expanded.has(b.id);
  }

  toggle(b: DiaryBet): void {
    if (!this.expanded.delete(b.id)) this.expanded.add(b.id);
  }

  // ---------------------------------------------------------------------------
  // Rätta, ändra och ta bort
  // ---------------------------------------------------------------------------

  started(l: DiaryLeg): boolean {
    return new Date(l.start).getTime() <= Date.now();
  }

  showResults(b: DiaryBet, l: DiaryLeg): boolean {
    return this.correcting.has(b.id) || (!b.settled && this.started(l));
  }

  toggleCorrecting(b: DiaryBet): void {
    if (!this.correcting.delete(b.id)) this.correcting.add(b.id);
  }

  /** Före avspark kan bara ogiltigt vara känt, t.ex. en inställd match. */
  resultOptions(l: DiaryLeg): { value: LegResult; label: string }[] {
    const options: { value: LegResult; label: string }[] = [];
    if (this.started(l)) {
      options.push({ value: 'won', label: 'Vann' }, { value: 'lost', label: 'Förlorade' });
      if (l.canRefund) options.push({ value: 'refund', label: 'Oavgjort, insatsen tillbaka' });
    }
    options.push({ value: 'void', label: 'Ogiltigt' });
    return options;
  }

  resultLabel(l: DiaryLeg): string {
    switch (l.result) {
      case 'won': return 'Vann';
      case 'lost': return 'Förlorade';
      case 'refund': return 'Insatsen tillbaka';
      case 'void': return 'Ogiltigt';
      default: return this.started(l) ? 'Inte rättat' : 'Inte startad';
    }
  }

  setResult(b: DiaryBet, l: DiaryLeg, result: LegResult): void {
    // En kupong som blir avgjord flyttas ner i listan. Håll den utfälld så att den går att följa.
    this.expanded.add(b.id);
    this.run(b.id, this.service.setResult(b.id, l.id, l.result === result ? null : result), 'Resultatet kunde inte sparas.');
  }

  startEdit(b: DiaryBet): void {
    this.deletingId = null;
    this.expanded.add(b.id);
    this.editing = {
      id: b.id,
      bookmaker: b.bookmaker,
      stake: this.decimal(b.stakePerRow),
      sizes: new Set(b.sizes),
      odds: Object.fromEntries(b.legs.map(l => [l.id, this.odds(l.odds)])),
      confirm: null,
      error: null,
    };
  }

  toggleSize(e: EditState, k: number): void {
    if (!e.sizes.delete(k)) e.sizes.add(k);
  }

  askSave(b: DiaryBet, e: EditState): void {
    const stake = parseDecimal(e.stake);
    const odds = b.legs.map(l => ({
      id: l.id,
      // Orörda fält behåller alla decimaler
      odds: e.odds[l.id] === this.odds(l.odds) ? l.odds : parseDecimal(e.odds[l.id]) ?? 0,
    }));
    if (!e.bookmaker.trim()) e.error = 'Skriv vilket spelbolag du använde.';
    else if (stake === null || stake <= 0) e.error = 'Skriv en insats per rad.';
    else if (e.sizes.size === 0) e.error = 'Välj minst en spelform.';
    else if (odds.some(o => o.odds <= 1)) e.error = 'Alla odds måste vara högre än 1,00.';
    else {
      e.error = null;
      e.confirm = { stake, odds };
    }
  }

  saveEdit(b: DiaryBet, e: EditState): void {
    if (!e.confirm) return;
    this.run(b.id, this.service.update(b.id, e.bookmaker.trim(), e.confirm.stake, [...e.sizes], e.confirm.odds),
      'Ändringen kunde inte sparas.', () => (this.editing = null));
  }

  askDelete(b: DiaryBet): void {
    this.editing = null;
    this.deletingId = b.id;
  }

  delete(b: DiaryBet): void {
    this.run(b.id, this.service.delete(b.id), 'Kupongen kunde inte tas bort.', () => {
      this.deletingId = null;
      this.service.savedSignature = null;
    });
  }

  private run(id: number, action: Observable<unknown>, message: string, done?: () => void): void {
    if (this.busyId !== null) return;
    this.busyId = id;
    action.subscribe({
      next: () => {
        this.busyId = null;
        done?.();
        this.load();
        this.live.refresh();
      },
      error: err => {
        this.busyId = null;
        const text = err?.status === 400 || err?.status === 404 ? err.error : null;
        this.snackBar.open(typeof text === 'string' ? text : message, 'Stäng', { duration: 6000, panelClass: ['snack-error'] });
        if (err?.status === 404) this.load();
      },
    });
  }

  // ---------------------------------------------------------------------------
  // Stängningsvärde
  // ---------------------------------------------------------------------------

  /** Hur mycket snittet säger, beroende på antalet spel. */
  sampleNote(n: number): string {
    if (n < 30) return `Med bara ${n} spel kan snittet lika gärna bero på slump.`;
    if (n < 200) return `${n} spel ger en fingervisning, men bevisar inget. Det behövs ofta flera hundra.`;
    return `${n} spel säger en del om oddsen du tar, men är ingen garanti för vinst.`;
  }

  closingText(l: DiaryLeg): string {
    const price = `${this.odds(l.closingFairOdds)} (${l.closingSource}, ${this.before(l.closingMinutesBefore)} före avspark)`;
    switch (l.closingStatus) {
      case 'closing':
        return `Stängningspris ${price}.`;
      case 'early':
        return `Inget stängningspris. Senaste priset var ${price}. Oddset var ${this.signedPct(l.earlyClv)} mot det, men det räknas inte i snittet.`;
      case 'pending':
        if (!this.diary?.budget.configured) return 'Stängningspriset kan inte hämtas utan nyckel till odds-API:t.';
        return l.closingFairOdds === null
          ? 'Stängningspriset hämtas strax före avspark, om datorn är på då.'
          : `Senaste pris ${price}. Ett nytt hämtas strax före avspark, om datorn är på då.`;
      case 'manual':
        return '';
      case 'no-league':
        return 'Stängningsvärde okänt: börsoddsen täcker inte ligan.';
      case 'no-market':
        return 'Stängningsvärde okänt: börsoddsen täcker inte den här spelformen.';
      default:
        return `Stängningsvärde okänt: ${this.missedReason(l.closingNote)}`;
    }
  }

  private missedReason(note: string | null): string {
    if (!this.diary?.budget.configured) return 'nyckel till odds-API:t saknas.';
    switch (note) {
      case 'match-missing': return 'matchen hittades inte hos källan.';
      case 'line-missing': return 'källan hade inget pris på spelet strax före avspark.';
      case 'not-newer': return 'spelet sparades så nära avspark att inget nyare pris hann hämtas.';
      case 'budget': return 'månadens tak för automatiska hämtningar var nått.';
      case 'reserve': return 'krediterna sparades till dina egna sökningar.';
      case 'credits-unknown': return 'saldot hos odds-API:t gick inte att läsa.';
      case 'fetch-failed': return 'odds-API:t svarade inte.';
      default: return 'inget pris hämtades före avspark. Datorn eller appen var troligen avstängd.';
    }
  }

  newsTag(l: DiaryLeg): { text: string; icon: string; cls: string } {
    return l.newsVerdict === 'ok' ? { text: 'Nyheter: OK', icon: 'check_circle', cls: 'good' }
      : l.newsVerdict === 'warning' ? { text: 'Nyheter: varning', icon: 'warning', cls: 'warn' }
        : { text: 'Nyheter: avstå', icon: 'block', cls: 'bad' };
  }

  isLink(source: string | null): boolean {
    return /^https?:\/\//i.test(source ?? '');
  }

  // ---------------------------------------------------------------------------
  // Format
  // ---------------------------------------------------------------------------

  sizesText(b: DiaryBet): string {
    return b.sizes.map(k => (k === b.legs.length && k > 1 ? `kombination av ${k}` : sizeLabel(k).toLowerCase())).join(' + ');
  }

  sizeOptions(b: DiaryBet): number[] {
    return b.legs.map((_, i) => i + 1);
  }

  before(minutes: number | null): string {
    if (minutes === null) return 'okänd tid';
    if (minutes < 60) return `${minutes} min`;
    if (minutes < 48 * 60) return `${Math.floor(minutes / 60)} h${minutes % 60 ? ` ${minutes % 60} min` : ''}`;
    return `${Math.floor(minutes / 1440)} dygn`;
  }

  decimal(v: number): string {
    return v.toLocaleString('sv-SE', { maximumFractionDigits: 2, useGrouping: false });
  }

  odds(v: number | null): string {
    return v === null ? 'okänt' : v.toFixed(2).replace('.', ',');
  }

  pct(v: number): string {
    return `${Math.round(v * 100)}\u00a0%`;
  }

  signedPct(v: number | null): string {
    if (v === null) return 'okänt';
    const s = Math.abs(v * 100).toFixed(1);
    return `${s === '0.0' ? '' : v > 0 ? '+' : '−'}${s.replace('.', ',')}\u00a0%`;
  }

  kr(v: number): string {
    return `${v.toLocaleString('sv-SE', { minimumFractionDigits: v % 1 ? 2 : 0, maximumFractionDigits: 2 })}\u00a0kr`;
  }

  signedKr(v: number): string {
    return `${v > 0 ? '+' : v < 0 ? '−' : ''}${this.kr(Math.abs(v))}`;
  }

  sign(v: number | null): string {
    return v === null || Math.abs(v) < 0.0005 ? '' : v > 0 ? 'pos' : 'neg';
  }
}
