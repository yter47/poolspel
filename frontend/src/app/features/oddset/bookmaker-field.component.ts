import { Component, EventEmitter, Input, Output } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { BOOKMAKERS } from '../../core/services/bookmaker';

/** Nyckel för ett känt bolag även om namnet skrevs för hand ("BetMGM"), annars null. */
export function knownBookmaker(value: string): string | null {
  return BOOKMAKERS.find(b => b.key === value.trim().toLowerCase())?.key ?? null;
}

/** Val av spelbolag: de fem kända eller ett eget namn. */
@Component({
  selector: 'app-bookmaker-field',
  standalone: true,
  imports: [FormsModule],
  template: `
    <label><span>Spelbolag</span>
      <select class="field" [ngModelOptions]="{ standalone: true }" [ngModel]="other ? '' : value" (ngModelChange)="pick($event)">
        @for (b of bookmakers; track b.key) { <option [value]="b.key">{{ b.label }}</option> }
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

  readonly bookmakers = BOOKMAKERS;
  private custom = false;

  get other(): boolean {
    return this.custom || !BOOKMAKERS.some(b => b.key === this.value);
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
