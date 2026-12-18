import { Component, EventEmitter, Input, Output } from '@angular/core';

export interface SegmentOption {
  value: string;
  label: string;
}

/** Segmenterad knappgrupp ("pill"-väljare), t.ex. Stryktipset / Europatipset. */
@Component({
  selector: 'app-segmented',
  standalone: true,
  template: `
    <div class="seg" role="radiogroup" [attr.aria-label]="ariaLabel">
      @for (o of options; track o.value) {
        <button type="button" role="radio" class="seg-btn"
                [class.active]="o.value === value"
                [attr.aria-checked]="o.value === value"
                (click)="select(o.value)">{{ o.label }}</button>
      }
    </div>
  `,
})
export class SegmentedComponent {
  @Input() options: SegmentOption[] = [];
  @Input() value = '';
  @Input() ariaLabel = '';
  @Output() valueChange = new EventEmitter<string>();

  select(value: string): void {
    if (value === this.value) return;
    this.value = value;
    this.valueChange.emit(value);
  }
}

export const GAME_OPTIONS: SegmentOption[] = [
  { value: 'stryktipset', label: 'Stryktipset' },
  { value: 'europatipset', label: 'Europatipset' },
];
