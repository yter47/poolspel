import { Component, EventEmitter, Output, inject } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MatIconModule } from '@angular/material/icon';
import { DiaryBet, LegResult, ManualLeg } from '../../core/models/oddset-diary.model';
import { binomial, sizeLabel } from '../../core/services/oddset-coupon';
import { OddsetDiaryService, newClientKey, parseDecimal } from '../../core/services/oddset-diary.service';
import { BookmakerFieldComponent } from './bookmaker-field.component';

const MAX_LEGS = 8;
const MAX_PARTS = 12;
/** Så långt namn servern sparar. */
const MAX_LABEL = 300;

interface LegForm {
  id: number;
  home: string;
  away: string;
  label: string;
  /** Valen i en bet builder (samma match, ett gemensamt odds). null = vanligt spel. */
  parts: { id: number; text: string }[] | null;
  odds: string;
  start: string;
  /** undefined = inte valt än, null = inte klart. */
  result: LegResult | null | undefined;
}

/** Lägger in en kupong som inte sparades när den lades. */
@Component({
  selector: 'app-oddset-manual',
  standalone: true,
  imports: [FormsModule, MatIconModule, BookmakerFieldComponent],
  template: `
    @if (!open) {
      <button type="button" class="btn btn-ghost btn-sm" (click)="start()">
        <mat-icon aria-hidden="true">add</mat-icon>Lägg in ett spel eller en bet builder
      </button>
    } @else {
      <form class="panel" (ngSubmit)="save()">
        <h2 class="panel-title">Lägg in ett spel</h2>
        <app-bookmaker-field [(value)]="bookmaker" />
        @for (l of legs; track l.id; let i = $index) {
          <fieldset>
            <legend>{{ legs.length > 1 ? 'Spel ' + (i + 1) : 'Spelet' }}</legend>
            <div class="chips kind" role="group" [attr.aria-label]="'Typ av spel ' + (i + 1)">
              <button type="button" class="chip-btn" [class.active]="!l.parts" [attr.aria-pressed]="!l.parts" (click)="setBuilder(l, false)">Vanligt spel</button>
              <button type="button" class="chip-btn" [class.active]="l.parts" [attr.aria-pressed]="!!l.parts" (click)="setBuilder(l, true)">Bet builder</button>
            </div>
            <label><span>Hemmalag</span>
              <input class="field wide" maxlength="200" autocomplete="off" [name]="'home' + l.id" [(ngModel)]="l.home" /></label>
            <label><span>Bortalag</span>
              <input class="field wide" maxlength="200" autocomplete="off" [name]="'away' + l.id" [(ngModel)]="l.away" /></label>
            @if (l.parts; as parts) {
              @for (p of parts; track p.id; let j = $index) {
                <label><span>Val {{ j + 1 }}</span>
                  <input class="field wide" maxlength="100" autocomplete="off" [placeholder]="j === 0 ? 'T.ex. Chelsea vinner' : 'T.ex. Över 2,5 mål'"
                         [name]="'part' + p.id" [(ngModel)]="p.text" /></label>
              }
              @if (parts.length < maxParts) {
                <button type="button" class="btn btn-ghost btn-sm" (click)="addPart(l)"><mat-icon aria-hidden="true">add</mat-icon>Fler val i samma match</button>
              }
            } @else {
              <label><span>Du spelade på</span>
                <input class="field wide" maxlength="300" autocomplete="off" placeholder="T.ex. Över 2,5 mål" [name]="'label' + l.id" [(ngModel)]="l.label" /></label>
            }
            <label><span>Matchstart</span>
              <input class="field wide" type="datetime-local" [name]="'start' + l.id" [(ngModel)]="l.start" /></label>
            <label><span>{{ l.parts ? 'Totalt odds' : 'Odds' }}</span>
              <input class="field" inputmode="decimal" autocomplete="off" [name]="'odds' + l.id" [(ngModel)]="l.odds" /></label>
            <div class="chips" role="group" [attr.aria-label]="'Resultat för spel ' + (i + 1)">
              @for (o of results; track o.label) {
                <button type="button" class="chip-btn" [class.active]="l.result === o.value" [attr.aria-pressed]="l.result === o.value"
                        (click)="l.result = o.value">{{ o.label }}</button>
              }
            </div>
            @if (legs.length > 1) {
              <button type="button" class="btn btn-ghost btn-sm" (click)="remove(l)">Ta bort spel {{ i + 1 }}</button>
            }
          </fieldset>
        }
        @if (legs.length < maxLegs) {
          <button type="button" class="btn btn-ghost btn-sm" (click)="add()"><mat-icon aria-hidden="true">add</mat-icon>Fler spel på kupongen</button>
        }
        @if (legs.length > 1) {
          <div class="chips" role="group" aria-label="Spelformer">
            @for (l of legs; track l.id; let i = $index) {
              <button type="button" class="chip-btn" [class.active]="sizes.has(i + 1)" [attr.aria-pressed]="sizes.has(i + 1)"
                      (click)="toggleSize(i + 1)">{{ i + 1 === legs.length ? 'Alla ' + legs.length + ' ihop' : sizeLabel(i + 1) }}</button>
            }
          </div>
        }
        <label><span>{{ rows === 1 ? 'Insats (kr)' : 'Insats per rad (kr)' }}</span>
          <input class="field" inputmode="decimal" autocomplete="off" name="stake" [(ngModel)]="stake" /></label>
        @if (rows > 1 && stakeValue) { <p class="sum">{{ rows }} rader, totalt {{ kr(rows * stakeValue) }}</p> }
        @if (payout !== null) { <p class="sum">Utbetalning: <strong>{{ kr(payout) }}</strong></p> }
        @if (error) { <p class="error" role="alert">{{ error }}</p> }
        <div class="actions">
          <button type="submit" class="btn btn-primary btn-sm" [disabled]="saving">{{ saving ? 'Sparar…' : 'Spara' }}</button>
          <button type="button" class="btn btn-ghost btn-sm" [disabled]="saving" (click)="open = false">Avbryt</button>
        </div>
      </form>
    }
  `,
  styles: `
    :host { display: block; }
    fieldset { margin: 8px 0 12px; padding: 12px 0 0; border: 0; border-top: 1px solid var(--border); min-width: 0; }
    legend { float: left; width: 100%; padding: 0 0 4px; font-weight: 700; }
    label { clear: both; display: flex; align-items: center; justify-content: space-between; gap: 12px; padding: 6px 0; font-size: 0.9rem; }
    .field { width: 100px; flex-shrink: 0; }
    .field.wide { width: 62%; min-width: 0; flex-shrink: 1; }
    .chips { padding: 6px 0; }
    .kind { clear: both; }
    .btn, .chip-btn { min-height: 44px; }
    .sum { margin: 6px 0 0; }
    .error { margin: 8px 0 0; color: var(--danger); }
    .actions { display: flex; gap: 8px; margin-top: 12px; }
  `,
})
export class OddsetManualComponent {
  private readonly diary = inject(OddsetDiaryService);

  @Output() saved = new EventEmitter<DiaryBet>();

  readonly maxLegs = MAX_LEGS;
  readonly maxParts = MAX_PARTS;
  readonly sizeLabel = sizeLabel;
  readonly results: { value: LegResult | null; label: string }[] = [
    { value: 'won', label: 'Vann' }, { value: 'lost', label: 'Förlorade' },
    { value: 'void', label: 'Ogiltigt' }, { value: null, label: 'Inte klart' },
  ];

  open = false;
  saving = false;
  error: string | null = null;
  bookmaker = 'betmgm';
  stake = '';
  sizes = new Set<number>([1]);
  legs: LegForm[] = [];
  private nextId = 0;
  private request: { content: string; key: string } | null = null;

  start(): void {
    this.legs = [this.emptyLeg('')];
    this.sizes = new Set([1]);
    this.stake = '';
    this.error = null;
    this.request = null;
    this.open = true;
  }

  add(): void {
    this.legs.push(this.emptyLeg(this.legs[this.legs.length - 1].start));
    this.sizes = new Set([this.legs.length]);
  }

  remove(l: LegForm): void {
    this.legs = this.legs.filter(x => x !== l);
    this.sizes = new Set([this.legs.length]);
  }

  setBuilder(l: LegForm, on: boolean): void {
    if (on === !!l.parts) return;
    l.parts = on ? [{ id: this.nextId++, text: l.label }, { id: this.nextId++, text: '' }] : null;
  }

  addPart(l: LegForm): void {
    l.parts?.push({ id: this.nextId++, text: '' });
  }

  toggleSize(k: number): void {
    if (!this.sizes.delete(k)) this.sizes.add(k);
  }

  get rows(): number {
    return [...this.sizes].reduce((sum, k) => sum + binomial(this.legs.length, k), 0);
  }

  get stakeValue(): number | null {
    return parseDecimal(this.stake);
  }

  /** Utbetalningen när allt på en enda rad är avgjort, att jämföra med vad bolaget betalade. */
  get payout(): number | null {
    const stake = this.stakeValue;
    if (!stake || this.rows !== 1 || this.legs.some(l => !l.result)) return null;
    if (this.legs.some(l => l.result === 'lost')) return 0;
    const odds = this.legs.map(l => (l.result === 'won' ? parseDecimal(l.odds) : 1));
    return odds.some(o => o === null) ? null : odds.reduce<number>((a, o) => a * o!, stake);
  }

  kr(v: number): string {
    return `${v.toLocaleString('sv-SE', { maximumFractionDigits: 2 })}\u00a0kr`;
  }

  save(): void {
    if (this.saving) return;
    const legs: ManualLeg[] = [];
    this.error = null;
    for (const [i, l] of this.legs.entries()) {
      const which = this.legs.length > 1 ? ` på spel ${i + 1}` : '';
      const odds = parseDecimal(l.odds);
      const start = new Date(l.start);
      if (!l.home.trim() || !l.away.trim()) return this.fail(`Skriv båda lagen${which}.`);
      const parts = l.parts?.map(p => p.text.trim()).filter(Boolean);
      if (parts && parts.length < 2) return this.fail(`Skriv minst två val i din bet builder${which}.`);
      const label = parts ? `Bet builder: ${parts.join(' + ')}` : l.label.trim();
      if (!label) return this.fail(`Skriv vad du spelade på${which}.`);
      if (label.length > MAX_LABEL) return this.fail(`Texten är för lång${which}. Korta ner valen lite.`);
      if (isNaN(start.getTime())) return this.fail(`Välj när matchen startade${which}.`);
      if (odds === null || odds <= 1) return this.fail(`Skriv ett odds över 1,00${which}.`);
      if (l.result === undefined) return this.fail(`Välj resultat${which}.`);
      legs.push({ homeTeam: l.home.trim(), awayTeam: l.away.trim(), label, start: start.toISOString(), odds, result: l.result });
    }
    const bookmaker = this.bookmaker.trim();
    const stake = this.stakeValue;
    if (!bookmaker) return this.fail('Skriv vilket spelbolag du använde.');
    if (this.sizes.size === 0) return this.fail('Välj minst en spelform.');
    if (!stake) return this.fail('Skriv en insats.');

    const sizes = [...this.sizes];
    // Samma innehåll igen får samma nyckel, så ett omskickat anrop ger ingen dubblett
    const content = JSON.stringify([bookmaker, stake, sizes, legs]);
    if (this.request?.content !== content) this.request = { content, key: newClientKey() };
    this.saving = true;
    this.diary.saveManual(this.request.key, bookmaker, stake, sizes, legs).subscribe({
      next: bet => {
        this.saving = false;
        this.open = false;
        this.saved.emit(bet);
      },
      error: err => {
        this.saving = false;
        this.fail(typeof err?.error === 'string' && err.status === 400 ? err.error : 'Kupongen kunde inte sparas. Försök igen.');
      },
    });
  }

  private fail(message: string): void {
    this.error = message;
  }

  private emptyLeg(start: string): LegForm {
    return { id: this.nextId++, home: '', away: '', label: '', parts: null, odds: '', start, result: undefined };
  }
}
