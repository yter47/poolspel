import { Component, EventEmitter, Input, Output } from '@angular/core';
import { FormsModule } from '@angular/forms';

const KNOWN: Record<string, string> = {
  betmgm: 'BetMGM', oddset: 'Oddset', leovegas: 'LeoVegas', unibet: 'Unibet', expekt: 'Expekt',
};
const STORAGE_KEY = 'poolspel.diary.bookmaker';

/** Visningsnamn för ett bolag. Egna namn visas som de skrevs. */
export function bookmakerName(key: string): string {
  return KNOWN[key] ?? key;
}

/** Bolaget som senast sparades i speldagboken på den här enheten. */
export function lastBookmaker(): string {
  try { return localStorage.getItem(STORAGE_KEY) || 'betmgm'; } catch { return 'betmgm'; }
}

export function rememberBookmaker(value: string): void {
  try { localStorage.setItem(STORAGE_KEY, value); } catch { /* förifylls bara inte nästa gång */ }
}

/** Val av spelbolag: de fem kända eller ett eget namn. */
@Component({
  selector: 'app-bookmaker-field',
  standalone: true,
  imports: [FormsModule],
  template: `
    <label><span>Spelbolag</span>
      <select class="field" [ngModelOptions]="{ standalone: true }" [ngModel]="other ? '' : value" (ngModelChange)="pick($event)">
        @for (k of keys; track k) { <option [value]="k">{{ name(k) }}</option> }
        <option value="">Annat…</option>
      </select>
    </label>
    @if (other) {
      <label><span>Bolagets namn</span>
        <input class="field" maxlength="50" autocomplete="off" [ngModelOptions]="{ standalone: true }"
               [ngModel]="value" (ngModelChange)="set($event)" />
      </label>
    }
  `,
  styles: `
    label { display: flex; align-items: center; justify-content: space-between; gap: 12px; padding: 6px 0; font-size: 0.9rem; }
    .field { width: 170px; flex-shrink: 0; }
    option { background: var(--surface-2); color: var(--text); }
  `,
})
export class BookmakerFieldComponent {
  @Input() value = '';
  @Output() valueChange = new EventEmitter<string>();

  readonly keys = Object.keys(KNOWN);
  readonly name = bookmakerName;
  private custom = false;

  get other(): boolean {
    return this.custom || !(this.value in KNOWN);
  }

  pick(key: string): void {
    this.custom = key === '';
    this.set(key);
  }

  set(value: string): void {
    this.value = value;
    this.valueChange.emit(value);
  }
}
