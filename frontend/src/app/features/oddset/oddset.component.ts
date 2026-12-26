import { Component, OnInit, inject } from '@angular/core';
import { DatePipe } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { MatIconModule } from '@angular/material/icon';
import { MatTooltipModule } from '@angular/material/tooltip';
import {
  BET_TYPES, BetType, MAX_ODDSET_EVENTS, OddsetService, ScanPeriod, TOP_FIVE_LEAGUES,
} from '../../core/services/oddset.service';
import { CouponSummary, binomial, sizeLabel, summarize, winChance } from '../../core/services/oddset-coupon';
import { BOOKMAKERS, BookmakerChoice, bookmakerLabel, priceLine } from '../../core/services/bookmaker';
import {
  CouponLeg, NewsVerdict, OddsetEvent, OddsetLeague, OddsetMatchAnalysis, OddsetSelection, SelectionKind,
} from '../../core/models/oddset.model';

import { OddsetNavComponent } from './oddset-nav.component';
import { OddsetSaveComponent } from './oddset-save.component';

/** Antal ligor som visas innan "Fler ligor". */
const TopLeagues = 12;
const ALTERNATIVES_PER_GROUP = 6;
/** Spel under den här chansen räknas som skrällar och döljs i värdelistan som standard. */
const LONGSHOT_LIMIT = 0.25;
const VALUE_LIST_MAX = 20;
/** Rader som visas i värdesökningen innan "Visa fler". */
const SCAN_PAGE = 25;
/** Så många av de bästa plusspelen nyhetskollas åt gången (samma gräns som i backend). */
const NEWS_CHECK_MAX = 10;

export const SCAN_PERIODS: { value: ScanPeriod; label: string }[] = [
  { value: 'today', label: 'Idag' },
  { value: 'tomorrow', label: 'I morgon' },
  { value: '3d', label: '3 dagar' },
  { value: '7d', label: '7 dagar' },
  { value: 'custom', label: 'Eget' },
];

/** Hela kupongen hos ett bolag. summary = null om bolaget saknar något av spelen. */
export interface CouponOffer {
  key: string;
  label: string;
  legs: CouponLeg[];
  missing: number;
  /** Något av spelen är okänt för att bolaget inte svarade. */
  unknown: boolean;
  summary: CouponSummary | null;
}

/** Ett spel med positivt förväntat värde, med matchen det hör till. */
export interface ValueBet {
  analysis: OddsetMatchAnalysis;
  selection: OddsetSelection;
}

@Component({
  selector: 'app-oddset',
  standalone: true,
  imports: [
    DatePipe, FormsModule, MatProgressSpinnerModule, MatSnackBarModule, MatIconModule, MatTooltipModule,
    OddsetNavComponent, OddsetSaveComponent,
  ],
  templateUrl: './oddset.component.html',
})
export class OddsetComponent implements OnInit {
  readonly state = inject(OddsetService);
  private readonly snackBar = inject(MatSnackBar);

  readonly maxEvents = MAX_ODDSET_EVENTS;
  readonly betTypeOptions = BET_TYPES;
  readonly sizeLabel = sizeLabel;
  readonly binomial = binomial;
  readonly Math = Math;
  readonly bookmakers: { key: BookmakerChoice; label: string }[] = [{ key: 'best', label: 'Bästa odds' }, ...BOOKMAKERS];
  readonly priceLine = priceLine;

  leagues: OddsetLeague[] = [];
  showAllLeagues = false;
  events: OddsetEvent[] = [];
  loadingLeagues = false;
  loadingEvents = false;
  analyzing = false;
  /** Om senaste/pågående analysen använde Claude (false = värdesökning med bara modellen). */
  withClaude = true;
  showLongshots = false;

  readonly scanPeriods = SCAN_PERIODS;
  scanning = false;
  newsChecking = false;
  scanSort: 'ev' | 'time' = 'ev';
  scanShown = SCAN_PAGE;
  showAllScanLeagues = false;

  /** Matcher där listan med andra spel är utfälld. */
  openAlternatives = new Set<number>();
  showRows = false;

  ngOnInit(): void {
    this.loadingLeagues = true;
    this.state.getLeagues().subscribe({
      next: leagues => {
        this.leagues = leagues;
        this.loadingLeagues = false;
        const start = this.state.activeLeague
          ?? leagues.find(l => l.path === 'england/premier_league' && l.matchCount !== 0)?.path
          ?? leagues.find(l => (l.matchCount ?? 0) > 0)?.path
          ?? leagues[0]?.path;
        if (start) this.selectLeague(start);
      },
      error: () => {
        this.loadingLeagues = false;
        this.snackBar.open('Kunde inte hämta ligor från Oddset', 'OK', { duration: 4000 });
      },
    });
  }

  get visibleLeagues(): OddsetLeague[] {
    if (this.showAllLeagues) return this.leagues;
    const top = this.leagues.filter(l => l.matchCount !== 0).slice(0, TopLeagues);
    const active = this.leagues.find(l => l.path === this.state.activeLeague);
    return active && !top.includes(active) ? [...top, active] : top;
  }

  leagueLabel(l: OddsetLeague): string {
    return l.country && !l.name.includes(l.country) && !l.popular ? `${l.name} (${l.country})` : l.name;
  }

  selectLeague(path: string): void {
    this.state.activeLeague = path;
    this.loadingEvents = true;
    this.state.getEvents(path).subscribe({
      next: events => {
        if (this.state.activeLeague !== path) return;
        this.events = events;
        this.loadingEvents = false;
      },
      error: () => {
        this.events = [];
        this.loadingEvents = false;
        this.snackBar.open('Kunde inte hämta matcher från Oddset', 'OK', { duration: 4000 });
      },
    });
  }

  // ---------------------------------------------------------------------------
  // Val av matcher
  // ---------------------------------------------------------------------------

  isSelected(e: OddsetEvent): boolean {
    return this.state.selected.has(e.id);
  }

  toggle(e: OddsetEvent): void {
    if (this.state.selected.has(e.id)) {
      this.state.remove(e.id);
      return;
    }
    if (this.state.selected.size >= this.maxEvents) {
      this.snackBar.open(`Högst ${this.maxEvents} matcher åt gången`, 'OK', { duration: 3000 });
      return;
    }
    this.state.selected.set(e.id, e);
  }

  get selectedEvents(): OddsetEvent[] {
    return [...this.state.selected.values()];
  }

  /** Valda matcher som saknar spel, eller ändrade speltyper sedan senaste analysen. */
  get needsAnalysis(): boolean {
    return this.state.analyzedBetTypes !== this.state.betTypesKey
      || this.selectedEvents.some(e => !this.state.analyses.some(a => a.eventId === e.id));
  }

  toggleBetType(t: BetType): void {
    if (this.state.betTypes.has(t)) {
      if (this.state.betTypes.size === 1) return; // minst en typ
      this.state.betTypes.delete(t);
    } else {
      this.state.betTypes.add(t);
    }
  }

  analyze(useClaude = true): void {
    const ids = this.selectedEvents.map(e => e.id);
    if (ids.length === 0 || this.analyzing) return;
    this.analyzing = true;
    this.withClaude = useClaude;
    this.openAlternatives.clear();
    this.state.analyze(ids, useClaude).subscribe({
      next: ({ analyses, claudeStatus }) => {
        this.state.applyAnalysis(analyses, claudeStatus);
        this.analyzing = false;
        const missing = ids.length - analyses.length;
        if (missing > 0) {
          this.snackBar.open(`${missing} match${missing > 1 ? 'er' : ''} har redan startat eller saknar odds`, 'OK',
            { duration: 4000 });
          for (const id of ids) if (!analyses.some(a => a.eventId === id)) this.state.selected.delete(id);
        }
      },
      error: err => {
        this.analyzing = false;
        this.snackBar.open(typeof err?.error === 'string' ? err.error : 'Analysen misslyckades', 'OK', { duration: 5000 });
      },
    });
  }

  clearAll(): void {
    this.state.clear();
    this.openAlternatives.clear();
  }

  // ---------------------------------------------------------------------------
  // Spel per match
  // ---------------------------------------------------------------------------

  leg(a: OddsetMatchAnalysis): CouponLeg | undefined {
    const l = this.state.legs.get(a.eventId);
    return l && this.state.legAt(l, this.state.bookmaker);
  }

  /** Namnet på bolaget i löpande text. */
  get bookmakerName(): string {
    return this.state.bookmaker === 'best' ? 'något av bolagen' : bookmakerLabel(this.state.bookmaker);
  }

  get bookmakerPaysNoMore(): string {
    return this.state.bookmaker === 'best' ? 'inget av bolagen betalar mer' : `${this.bookmakerName} betalar inte mer`;
  }

  /** Bolag utan odds för några av matcherna, skilt på "svarade inte" (okänt) och "har inte matchen". */
  bookmakerGaps(analyses: OddsetMatchAnalysis[]): string[] {
    const count = (n: number) => `${n} ${n === 1 ? 'match' : 'matcher'}`;
    return BOOKMAKERS.flatMap(b => {
      const failed = analyses.filter(a => a.failedBookmakers?.includes(b.key)).length;
      const absent = analyses.filter(a => a.missingBookmakers?.includes(b.key)).length;
      return [
        ...(failed ? [`${b.label} svarade inte (${count(failed)}). Oddsen är okända – försök igen om några minuter.`] : []),
        ...(absent ? [`${b.label} har inte lagt ut ${count(absent)}.`] : []),
      ];
    });
  }

  /** Varför valt bolag inte har några odds i matchen, eller null om det har det. */
  noOddsReason(a: OddsetMatchAnalysis): string | null {
    const key = this.state.bookmaker;
    if (a.failedBookmakers?.includes(key)) return `Odds från ${bookmakerLabel(key)} kunde inte hämtas.`;
    if (a.missingBookmakers?.includes(key)) return `${bookmakerLabel(key)} har inte lagt ut matchen.`;
    return null;
  }

  /** Valt bolag saknar odds i alla matcher, så "inga plusspel" vore ett falskt besked. */
  noOddsAtAll(analyses: OddsetMatchAnalysis[]): boolean {
    return analyses.length > 0 && analyses.every(a => this.noOddsReason(a));
  }

  /** Förslaget gjordes med ett annat bolags odds. Då gäller inte motiveringen längre. */
  pickedElsewhere(a: OddsetMatchAnalysis): string | null {
    if (!a.pickedFor || a.pickedFor === this.state.bookmaker) return null;
    return a.pickedFor === 'best' ? 'högsta oddset bland bolagen' : `odds från ${bookmakerLabel(a.pickedFor)}`;
  }

  isChosen(a: OddsetMatchAnalysis, s: OddsetSelection): boolean {
    return this.leg(a)?.selection.id === s.id;
  }

  isPick(a: OddsetMatchAnalysis, s: OddsetSelection): boolean {
    return a.pick?.selection.id === s.id;
  }

  choose(a: OddsetMatchAnalysis, s: OddsetSelection): void {
    this.state.choose(a, s);
    this.openAlternatives.delete(a.eventId);
  }

  toggleAlternatives(id: number): void {
    if (this.openAlternatives.has(id)) this.openAlternatives.delete(id);
    else this.openAlternatives.add(id);
  }

  remove(a: OddsetMatchAnalysis): void {
    this.state.remove(a.eventId);
  }

  get claudeWarning(): string | null {
    switch (this.state.claudeStatus) {
      case 'no-credits':
        return 'Claude-saldot är slut (eller en utgiftsgräns är nådd), så modellen valde spelen. Fyll på under Billing i Claude Console.';
      case 'auth':
        return 'Claude API-nyckeln fungerar inte, så modellen valde spelen.';
      case 'refused':
      case 'error':
        return 'Claude svarade inte den här gången, så modellen valde spelen. Försök igen om en stund.';
      default:
        return null;
    }
  }

  // ---------------------------------------------------------------------------
  // Kupong
  // ---------------------------------------------------------------------------

  readonly winChance = winChance;
  private offersKey = '';
  private offersCache: CouponOffer[] = [];

  /** Kupongen hos varje bolag. En kombination måste läggas hos ett och samma bolag. */
  get couponOffers(): CouponOffer[] {
    const legs = this.state.analyses.map(a => this.state.legs.get(a.eventId)).filter((l): l is CouponLeg => !!l);
    const sizes = [...this.state.sizes].filter(k => k <= legs.length);
    const key = JSON.stringify([legs, sizes, this.validStake]);
    if (key === this.offersKey) return this.offersCache;
    this.offersKey = key;
    this.offersCache = BOOKMAKERS.map(b => {
      const at = legs.map(l => this.state.legAt(l, b.key));
      const missing = at.filter(l => l.missing).length;
      const unknown = at.some(l => l.missing && this.state.analyses
        .find(a => a.eventId === l.eventId)?.failedBookmakers?.includes(b.key));
      return { ...b, legs: at, missing, unknown, summary: missing ? null : summarize(at, sizes, this.validStake) };
    });
    return this.offersCache;
  }

  /** Bolaget som kupongen räknas hos: det valda, eller det som ger mest tillbaka. */
  get couponOffer(): CouponOffer {
    const offers = this.couponOffers;
    return offers.find(o => o.key === this.state.bookmaker)
      ?? offers.filter(o => o.summary)
        .reduce<CouponOffer | null>((a, b) => (!a || b.summary!.expectedReturn > a.summary!.expectedReturn + 1e-9 ? b : a), null)
      ?? offers[0];
  }

  get couponLegs(): CouponLeg[] {
    return this.couponOffer.legs;
  }

  get sizeOptions(): number[] {
    return Array.from({ length: this.couponLegs.length }, (_, i) => i + 1);
  }

  toggleSize(k: number): void {
    if (this.state.sizes.has(k)) this.state.sizes.delete(k);
    else this.state.sizes.add(k);
  }

  get summary(): CouponSummary | null {
    return this.couponOffer.summary;
  }

  /** Valda spelformer som passar antalet spel. */
  get validSizes(): number[] {
    return [...this.state.sizes].filter(k => k <= this.couponLegs.length).sort((a, b) => a - b);
  }

  get validRows(): number {
    return this.validSizes.reduce((n, k) => n + binomial(this.couponLegs.length, k), 0);
  }

  get validStake(): number {
    const s = Number(this.state.stake);
    return Number.isFinite(s) && s > 0 ? s : 0;
  }

  // ---------------------------------------------------------------------------
  // Format
  // ---------------------------------------------------------------------------

  odds(v: number | null | undefined): string {
    return v ? v.toFixed(2).replace('.', ',') : '–';
  }

  pct(p: number | null | undefined): string {
    return p === null || p === undefined ? '–' : `${Math.round(p * 100)}\u00a0%`;
  }

  ev(v: number): string {
    const s = Math.abs(v * 100).toFixed(1).replace('.', ',');
    return `${v > 0 ? '+' : v < 0 ? '−' : ''}${s}\u00a0%`;
  }

  evClass(v: number): string {
    return v > 0.005 ? 'pos' : v < -0.05 ? 'neg' : 'muted';
  }

  kr(v: number): string {
    return `${Math.round(v).toLocaleString('sv-SE')} kr`;
  }

  confidenceLabel(c: string): string {
    return c === 'high' ? 'Hög säkerhet' : c === 'medium' ? 'Medelsäkerhet' : 'Låg säkerhet';
  }

  /**
   * Alla spel i de analyserade matcherna där vår sannolikhet ger positivt förväntat värde,
   * bland de speltyper som är påslagna. Bäst värde först.
   */
  get valueBets(): ValueBet[] {
    const kinds = new Set<string>([...this.state.betTypes]);
    if (kinds.has('result')) kinds.add('dnb');
    const result: ValueBet[] = [];
    for (const a of this.state.analyses) {
      const v = this.state.view(a);
      for (const s of [...v.candidates, ...v.scorers]) {
        if (s.ev <= 0 || !kinds.has(s.kind)) continue;
        if (!this.showLongshots && s.probability < LONGSHOT_LIMIT) continue;
        result.push({ analysis: a, selection: s });
      }
    }
    return result.sort((x, y) => y.selection.ev - x.selection.ev).slice(0, VALUE_LIST_MAX);
  }

  /** Antal plusspel som döljs för att chansen är under gränsen. */
  get hiddenLongshots(): number {
    if (this.showLongshots) return 0;
    let n = 0;
    for (const a of this.state.analyses.map(x => this.state.view(x)))
      for (const s of [...a.candidates, ...a.scorers])
        if (s.ev > 0 && s.probability < LONGSHOT_LIMIT) n++;
    return n;
  }

  // ---------------------------------------------------------------------------
  // Värdesökning över ligor och period
  // ---------------------------------------------------------------------------

  /** Ligor med börsodds: topp 5 först, sedan resten med matcher. */
  get scanLeagues(): OddsetLeague[] {
    const sharp = this.leagues.filter(l => l.sharp && l.matchCount !== 0);
    const top = TOP_FIVE_LEAGUES.map(p => sharp.find(l => l.path === p)).filter((l): l is OddsetLeague => !!l);
    const rest = sharp.filter(l => !TOP_FIVE_LEAGUES.includes(l.path));
    const shown = this.showAllScanLeagues ? rest : rest.filter(l => this.state.scanPaths.has(l.path));
    return [...top, ...shown];
  }

  get hasMoreScanLeagues(): boolean {
    return this.leagues.some(l => l.sharp && l.matchCount !== 0 && !TOP_FIVE_LEAGUES.includes(l.path)
      && !this.state.scanPaths.has(l.path));
  }

  toggleScanLeague(path: string): void {
    if (this.state.scanPaths.has(path)) this.state.scanPaths.delete(path);
    else this.state.scanPaths.add(path);
  }

  /** Periodens start och slut i lokal tid. */
  get scanRange(): { from: Date; to: Date } | null {
    const now = new Date();
    const day = (offset: number) => {
      const d = new Date(now);
      d.setHours(0, 0, 0, 0);
      d.setDate(d.getDate() + offset);
      return d;
    };
    switch (this.state.scanPeriod) {
      case 'today': return { from: now, to: day(1) };
      case 'tomorrow': return { from: day(1), to: day(2) };
      case '3d': return { from: now, to: new Date(now.getTime() + 3 * 86_400_000) };
      case '7d': return { from: now, to: new Date(now.getTime() + 7 * 86_400_000) };
      case 'custom': {
        const from = new Date(this.state.scanFrom), to = new Date(this.state.scanTo);
        return isNaN(from.getTime()) || isNaN(to.getTime()) || to <= from ? null : { from, to };
      }
    }
  }

  setScanPeriod(p: ScanPeriod): void {
    this.state.scanPeriod = p;
    if (p === 'custom' && !this.state.scanFrom) {
      const pad = (n: number) => String(n).padStart(2, '0');
      const local = (d: Date) =>
        `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(d.getMinutes())}`;
      const now = new Date();
      this.state.scanFrom = local(now);
      this.state.scanTo = local(new Date(now.getTime() + 2 * 86_400_000));
    }
  }

  /** Ungefärlig kostnad hos odds-API:t (2 anrop per liga, 0 om ligan hämtats de senaste 10 minuterna). */
  get scanCost(): number {
    return this.state.scanPaths.size * 2;
  }

  scanValue(): void {
    const range = this.scanRange;
    const paths = [...this.state.scanPaths];
    if (!range || paths.length === 0 || this.scanning) return;
    this.scanning = true;
    this.scanShown = SCAN_PAGE;
    this.state.runScan(paths, range.from, range.to).subscribe({
      next: r => {
        this.scanning = false;
        if (r.matchesInPeriod === 0)
          this.snackBar.open('Inga matcher i perioden i de valda ligorna', 'OK', { duration: 4000 });
      },
      error: err => {
        this.scanning = false;
        this.snackBar.open(typeof err?.error === 'string' ? err.error : 'Sökningen misslyckades', 'OK', { duration: 5000 });
      },
    });
  }

  private scanCandidates(longshots: boolean): ValueBet[] {
    const kinds = new Set<string>([...this.state.betTypes]);
    if (kinds.has('result')) kinds.add('dnb');
    const result: ValueBet[] = [];
    for (const a of this.state.scan?.analyses ?? []) {
      const v = this.state.view(a);
      for (const s of [...v.candidates, ...v.scorers]) {
        if (s.ev <= 0 || !kinds.has(s.kind)) continue;
        if ((s.probability < LONGSHOT_LIMIT) !== longshots && !this.showLongshots) continue;
        result.push({ analysis: a, selection: s });
      }
    }
    return result;
  }

  /** Plusspel i värdesökningen, högst värde eller tidigast först. */
  get scanBets(): ValueBet[] {
    const list = this.scanCandidates(false);
    return this.scanSort === 'ev'
      ? list.sort((x, y) => y.selection.ev - x.selection.ev)
      : list.sort((x, y) => x.analysis.start.localeCompare(y.analysis.start) || y.selection.ev - x.selection.ev);
  }

  get scanHiddenLongshots(): number {
    return this.showLongshots ? 0 : this.scanCandidates(true).length;
  }

  get scanMatchesWithValue(): number {
    return new Set(this.scanBets.map(v => v.analysis.eventId)).size;
  }

  get scanSharpCount(): number {
    return (this.state.scan?.analyses ?? []).filter(a => a.sharpSource).length;
  }

  addScanBet(v: ValueBet): void {
    if (!this.state.addFromScan(v.analysis, v.selection)) {
      this.snackBar.open(`Kupongen har redan ${this.maxEvents} matcher`, 'OK', { duration: 3000 });
      return;
    }
    this.snackBar.open(`${v.selection.label} lagt på kupongen`, 'OK', { duration: 2500 });
  }

  /** De bästa plusspelen (högst värde) som inte redan nyhetskollats. */
  get newsTargets(): ValueBet[] {
    return [...this.scanBets]
      .sort((x, y) => y.selection.ev - x.selection.ev)
      .filter(v => {
        const n = this.news(v);
        return !n || n.verdict === 'unknown';
      })
      .slice(0, NEWS_CHECK_MAX);
  }

  news(v: ValueBet): NewsVerdict | undefined {
    return this.state.newsFor(v.analysis.eventId, v.selection.id);
  }

  newsLabel(n: NewsVerdict): { text: string; icon: string; cls: string } {
    switch (n.verdict) {
      case 'ok': return { text: 'OK', icon: 'check_circle', cls: 'good' };
      case 'warning': return { text: 'Varning', icon: 'warning', cls: 'warn' };
      case 'avoid': return { text: 'Avstå', icon: 'block', cls: 'bad' };
      case 'no-source': return { text: 'Ingen källa', icon: 'help', cls: '' };
      default: return { text: 'Ej kollad', icon: 'help', cls: '' };
    }
  }

  checkNews(): void {
    const targets = this.newsTargets;
    if (targets.length === 0 || this.newsChecking) return;
    this.newsChecking = true;
    this.state.checkNews(targets).subscribe({
      next: r => {
        this.newsChecking = false;
        const msg = this.newsStatusMessage(r.claudeStatus);
        if (msg) this.snackBar.open(msg, 'OK', { duration: 6000 });
      },
      error: err => {
        this.newsChecking = false;
        this.snackBar.open(typeof err?.error === 'string' ? err.error : 'Nyhetskollen misslyckades', 'OK', { duration: 5000 });
      },
    });
  }

  private newsStatusMessage(status: string): string | null {
    switch (status) {
      case 'off': return 'Claude är avstängt eller saknar API-nyckel.';
      case 'no-credits': return 'Claude-saldot är slut. Fyll på under Billing i Claude Console.';
      case 'auth': return 'Claude API-nyckeln fungerar inte.';
      case 'refused': case 'error': return 'Claude svarade inte den här gången. Försök igen om en stund.';
      default: return null;
    }
  }

  usd(v: number): string {
    return `${v.toLocaleString('sv-SE', { minimumFractionDigits: 2, maximumFractionDigits: 2 })}\u00a0$`;
  }

  /** Sammanfattning av börsoddsen i senaste analysen. */
  get sharpInfo(): { source: string; covered: number; total: number; updated: string | null; missing: string[] } | null {
    const all = this.state.analyses;
    const withSharp = all.filter(a => a.sharpSource);
    const missing = all.filter(a => !a.sharpSource && a.sharpNote)
      .map(a => `${a.homeTeam} – ${a.awayTeam} (${a.sharpNote!.toLowerCase()})`);
    if (withSharp.length === 0 && missing.length === 0) return null;
    const sources = [...new Set(withSharp.map(a => a.sharpSource!))];
    const times = withSharp.map(a => a.sharpUpdated).filter((t): t is string => !!t).sort();
    const updated = times.length
      ? new Date(times[0]).toLocaleTimeString('sv-SE', { hour: '2-digit', minute: '2-digit' })
      : null;
    return { source: sources.join(' och ') || 'börsen', covered: withSharp.length, total: all.length, updated, missing };
  }

  chooseValue(v: ValueBet): void {
    this.state.choose(v.analysis, v.selection);
    this.snackBar.open(`${v.selection.label} lagt på kupongen`, 'OK', { duration: 2500 });
  }

  /** Alternativ grupperade per speltyp: de bästa värdena i varje grupp, plus det valda spelet. */
  alternatives(a: OddsetMatchAnalysis): { title: string; items: OddsetSelection[] }[] {
    const groups: { title: string; kinds: SelectionKind[] }[] = [
      { title: 'Resultat', kinds: ['result', 'dnb'] },
      { title: 'Mål', kinds: ['goals'] },
      { title: 'Hörnor', kinds: ['corners'] },
      { title: 'Kort', kinds: ['cards'] },
      { title: 'Skott på mål', kinds: ['shots'] },
    ];
    return groups
      .map(g => {
        const all = this.state.view(a).candidates.filter(s => g.kinds.includes(s.kind));
        const items = all.slice(0, ALTERNATIVES_PER_GROUP);
        for (const s of all.slice(ALTERNATIVES_PER_GROUP)) {
          if (this.isChosen(a, s) || this.isPick(a, s)) items.push(s);
        }
        return { title: g.title, items };
      })
      .filter(g => g.items.length > 0);
  }
}
