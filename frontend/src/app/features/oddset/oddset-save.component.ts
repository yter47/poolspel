import { Component, Input, inject } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MatIconModule } from '@angular/material/icon';
import { RouterLink } from '@angular/router';
import { CouponLeg } from '../../core/models/oddset.model';
import { LegToSave, OddsetDiaryService, newClientKey, parseDecimal } from '../../core/services/oddset-diary.service';
import { BookmakerFieldComponent, knownBookmaker } from './bookmaker-field.component';
import { OddsetService } from '../../core/services/oddset.service';

/** Sparar kupongen i dagboken så som den faktiskt lades. */
@Component({
  selector: 'app-oddset-save',
  standalone: true,
  imports: [FormsModule, MatIconModule, RouterLink, BookmakerFieldComponent],
  template: `
    @if (saved) {
      <p class="facit-note" role="status">
        <mat-icon aria-hidden="true">check_circle</mat-icon>
        <span>Kupongen är sparad. <a routerLink="/oddset/dagbok">Öppna speldagboken</a></span>
      </p>
    } @else if (!open) {
      <button type="button" class="btn btn-ghost btn-sm save-open" (click)="start()">
        <mat-icon aria-hidden="true">book</mat-icon>Jag har lagt kupongen
      </button>
    } @else {
      <form class="save-form" (ngSubmit)="save()">
        <h3>Spara i speldagboken</h3>
        <app-bookmaker-field [value]="bookmaker" (valueChange)="picked = $event" />
        <p class="hint">Ändra oddsen till dem du faktiskt fick. Ett tomt fält betyder att appen inte har bolagets odds.</p>
        @for (l of legs; track l.eventId) {
          <label class="save-leg">
            <span>{{ l.selection.label }}<small>{{ l.match }} · {{ l.selection.market }}</small></span>
            <input class="field" inputmode="decimal" autocomplete="off" [name]="'odds' + l.eventId"
                   [ngModel]="oddsText(l)" (ngModelChange)="edited.set(key(l), $event)"
                   [attr.aria-label]="'Odds för ' + l.selection.label" [attr.aria-invalid]="takenOdds(l) === null" />
          </label>
        }
        <p class="save-sum">{{ rows }} {{ rows === 1 ? 'rad' : 'rader' }} × {{ kr(stake) }} = <strong>{{ kr(rows * stake) }}</strong></p>
        @if (error) { <p class="save-error" role="alert">{{ error }}</p> }
        <div class="save-actions">
          <button type="submit" class="btn btn-primary btn-sm" [disabled]="saving">{{ saving ? 'Sparar…' : 'Spara kupongen' }}</button>
          <button type="button" class="btn btn-ghost btn-sm" (click)="open = false" [disabled]="saving">Avbryt</button>
        </div>
      </form>
    }
  `,
  styles: `
    :host { display: block; margin-top: 14px; }
    a { color: var(--accent); }
    .save-form { padding: 14px; border: 1px solid var(--border); border-radius: var(--radius-md); background: rgba(255, 255, 255, 0.025); }
    h3 { margin: 0; font-size: 1rem; }
    .hint { margin: 4px 0 10px; color: var(--text-2); }
    .save-leg { display: flex; align-items: center; justify-content: space-between; gap: 12px; padding: 8px 0; font-size: 0.9rem; }
    .save-leg span { min-width: 0; overflow-wrap: anywhere; font-weight: 600; }
    .save-leg small { display: block; font-weight: 400; color: var(--text-2); }
    .save-leg .field { width: 92px; flex-shrink: 0; text-align: right; }
    .field[aria-invalid='true'] { border-color: var(--danger); }
    .save-sum { margin: 8px 0 0; font-size: 0.9rem; }
    .save-error { margin: 8px 0 0; color: var(--danger); font-size: 0.85rem; }
    .save-actions { display: flex; flex-wrap: wrap; gap: 8px; margin-top: 12px; }
    .btn { min-height: 44px; }
  `,
})
export class OddsetSaveComponent {
  private readonly diary = inject(OddsetDiaryService);
  private readonly state = inject(OddsetService);

  @Input({ required: true }) legs: CouponLeg[] = [];
  @Input({ required: true }) sizes: number[] = [];
  @Input({ required: true }) rows = 0;
  @Input({ required: true }) stake = 0;
  /** Bolaget som kupongen räknas hos. Förifylls i formuläret. */
  @Input({ required: true }) couponBookmaker = '';

  /** Bolaget som användaren har valt i formuläret. */
  picked: string | null = null;
  open = false;
  saving = false;
  error: string | null = null;
  /** Ändrade odds som text, per match och spel. */
  readonly edited = new Map<string, string>();
  private request: { content: string; key: string } | null = null;

  /** Kupongens innehåll. Ändras något går den att spara igen. */
  private get signature(): string {
    return JSON.stringify([this.legs.map(l => this.key(l)), this.sizes, this.stake, this.couponBookmaker]);
  }

  get bookmaker(): string {
    return this.picked ?? this.couponBookmaker;
  }

  get saved(): boolean {
    return this.diary.savedSignature === this.signature;
  }

  key(l: CouponLeg): string {
    return `${l.eventId}|${l.selection.id}`;
  }

  /** Valda bolagets odds, eller null om appen inte har dem. Aldrig ett annat bolags odds. */
  private listedOdds(l: CouponLeg): number | null {
    const key = knownBookmaker(this.bookmaker);
    const at = key ? this.state.legAt(l, key) : null;
    return at && !at.missing ? at.selection.odds : null;
  }

  oddsText(l: CouponLeg): string {
    return this.edited.get(this.key(l)) ?? this.listedOdds(l)?.toFixed(2).replace('.', ',') ?? '';
  }

  takenOdds(l: CouponLeg): number | null {
    // Orörda odds sparas med alla decimaler
    const odds = this.edited.has(this.key(l)) ? parseDecimal(this.edited.get(this.key(l))) : this.listedOdds(l);
    return odds !== null && odds > 1 ? odds : null;
  }

  kr(v: number): string {
    return `${v.toLocaleString('sv-SE', { maximumFractionDigits: 2 })} kr`;
  }

  start(): void {
    this.open = true;
    this.error = null;
    this.picked = null;
    this.edited.clear();
  }

  save(): void {
    if (this.saving) return;
    const legs: LegToSave[] = [];
    for (const leg of this.legs) {
      const odds = this.takenOdds(leg);
      const analysis = this.state.analyses.find(a => a.eventId === leg.eventId);
      if (odds === null || !analysis) {
        this.error = `Skriv ett odds över 1,00 för ${leg.selection.label}.`;
        return;
      }
      legs.push({ leg, analysis, odds, news: this.state.newsFor(leg.eventId, leg.selection.id) });
    }
    const bookmaker = this.bookmaker.trim();
    if (!bookmaker) {
      this.error = 'Skriv vilket spelbolag du använde.';
      return;
    }
    if (this.stake <= 0) {
      this.error = 'Skriv en insats per rad.';
      return;
    }

    const signature = this.signature;
    const content = signature + JSON.stringify([bookmaker, ...legs.map(l => l.odds)]);
    if (this.request?.content !== content) this.request = { content, key: newClientKey() };
    this.saving = true;
    this.error = null;
    this.diary.save(this.request.key, bookmaker, this.stake, this.sizes, legs).subscribe({
      next: () => {
        this.saving = false;
        this.open = false;
        this.request = null;
        this.diary.savedSignature = signature;
      },
      error: err => {
        this.saving = false;
        this.error = typeof err?.error === 'string' && err.status === 400
          ? err.error : 'Kupongen kunde inte sparas. Försök igen.';
      },
    });
  }
}
