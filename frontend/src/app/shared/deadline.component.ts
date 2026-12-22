import { Component, Input, inject } from '@angular/core';
import { DatePipe } from '@angular/common';
import { MatIconModule } from '@angular/material/icon';
import { ClockService } from '../core/services/clock.service';
import { CLOSING_SOON_MS } from '../core/services/handin.service';
import { countdown } from './time-text';

/** Spelstoppet, med varning när det är nära eller har passerat. */
@Component({
  selector: 'app-deadline',
  standalone: true,
  imports: [DatePipe, MatIconModule],
  styles: ':host { display: contents; }',
  template: `
    @if (msLeft <= 0) {
      <div class="banner" role="alert">
        <mat-icon aria-hidden="true">event_busy</mat-icon>
        <span><strong>Omgången har stängt</strong> ({{ closeTime | date:'EEE d MMM, HH:mm':'':'sv' }}).
          Det går inte längre att lämna in den.</span>
      </div>
    } @else if (msLeft <= soon) {
      <div class="banner">
        <mat-icon aria-hidden="true">alarm</mat-icon>
        <span><strong>{{ text }}</strong> (kl. {{ closeTime | date:'HH:mm':'':'sv' }}). Lämna marginal för att betala.</span>
      </div>
    } @else if (text) {
      <p class="control-note" style="margin:0">{{ text }}, {{ closeTime | date:'EEE d MMM, HH:mm':'':'sv' }}</p>
    }
  `,
})
export class DeadlineComponent {
  private readonly clock = inject(ClockService);
  @Input({ required: true }) closeTime = '';
  /** Dölj vanlig nedräkning och visa bara varningar. */
  @Input() warnOnly = false;

  readonly soon = CLOSING_SOON_MS;

  get msLeft(): number {
    const ms = new Date(this.closeTime).getTime() - this.clock.now;
    return Number.isNaN(ms) ? Infinity : ms;
  }

  get text(): string {
    return this.warnOnly && this.msLeft > this.soon ? '' : countdown(this.closeTime, this.clock.now);
  }
}
