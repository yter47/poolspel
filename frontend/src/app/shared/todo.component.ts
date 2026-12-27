import { Component, inject } from '@angular/core';
import { DatePipe } from '@angular/common';
import { NavigationEnd, Router, RouterLink } from '@angular/router';
import { MatIconModule } from '@angular/material/icon';
import { filter } from 'rxjs';
import { LiveCoupon, TodoItem } from '../core/models/live.model';
import { ClockService } from '../core/services/clock.service';
import { LiveService } from '../core/services/live.service';

/** Överst på alla sidor: kupongen som pågår och sådant som kan ha glömts. */
@Component({
  selector: 'app-todo',
  standalone: true,
  imports: [DatePipe, RouterLink, MatIconModule],
  styles: `
    .live { display: flex; align-items: center; margin-bottom: 10px; background: var(--accent); }
    .live a {
      flex: 1; min-width: 0; display: flex; justify-content: space-between; align-items: center; gap: 10px; min-height: 48px; padding: 6px 0 6px 12px;
      color: #000; font: 400 1.35rem/1 var(--tv); text-decoration: none;
    }
    .live button { flex-shrink: 0; color: #000; }
    ul { list-style: none; margin: 0 0 14px; padding: 0; border: 1px solid var(--cyan); }
    li { display: flex; align-items: center; gap: 4px; padding-left: 12px; font-size: 0.88rem; line-height: 1.3; }
    li + li { border-top: 1px solid var(--border); }
    .text { flex: 1; min-width: 0; padding: 9px 0; }
    .text a { display: inline-block; padding: 4px 0; color: var(--cyan); }
    button { flex-shrink: 0; display: grid; place-items: center; width: 44px; height: 44px; padding: 0; border: 0; background: none; color: var(--text-2); cursor: pointer; }
  `,
  template: `
    @if (!quiet) {
      @for (c of live.bars; track c.systemId) {
        <div class="live">
          <a routerLink="/live"><span>376 {{ name(c.game) }}</span><span>{{ status(c) }}</span></a>
          <button type="button" (click)="live.hideBar(c)" [attr.aria-label]="'Ta bort raden för ' + name(c.game)"><mat-icon aria-hidden="true">close</mat-icon></button>
        </div>
      }
    }
    @if (!quiet && items.length > 0) {
      <ul aria-label="Kvar att göra">
        @for (t of items; track t.key) {
          <li>
            <span class="text">
              @switch (t.kind) {
                @case ('closing') {
                  <b>{{ name(t.game) }} stänger {{ day(t) }} {{ t.closeTime | date:'HH.mm' }}.</b> Inget är markerat som spelat.
                  @if (t.count > 0 && !path.startsWith('/mina-system')) { <a routerLink="/mina-system">Markera som spelat</a> }
                }
                @case ('unmarked') {
                  <b>{{ name(t.game) }} {{ t.drawNumber }} har stängt.</b> Spelade du {{ t.count === 1 ? 'systemet du sparade' : 'något av systemen du sparade' }}?
                  @if (!path.startsWith('/mina-system')) { <a routerLink="/mina-system">Markera som spelat</a> }
                }
                @case ('results') {
                  <b>{{ t.count }} spel i Speldagboken väntar på resultat.</b>
                  @if (!path.startsWith('/oddset/dagbok')) { <a routerLink="/oddset/dagbok">Fyll i</a> }
                }
              }
            </span>
            <button type="button" (click)="live.hide(t)" aria-label="Dölj påminnelsen"><mat-icon aria-hidden="true">close</mat-icon></button>
          </li>
        }
      </ul>
    }
  `,
})
export class TodoComponent {
  readonly live = inject(LiveService);
  private readonly clock = inject(ClockService);
  path = '';

  constructor() {
    inject(Router).events.pipe(filter((e): e is NavigationEnd => e instanceof NavigationEnd))
      .subscribe(e => (this.path = e.urlAfterRedirects));
  }

  /** Under inmatningen och på livesidan ska inget störa. */
  get quiet(): boolean {
    return this.path === '' || this.path.startsWith('/lamna-in') || this.path.startsWith('/live');
  }

  /** En omgång som stängt sedan listan hämtades är inte längre "stänger snart". */
  get items(): TodoItem[] {
    return this.live.todo.filter(t => t.kind !== 'closing' || new Date(t.closeTime!).getTime() > this.clock.now);
  }

  name(game: string | null): string {
    return game === 'europatipset' ? 'Europatipset' : 'Stryktipset';
  }

  day(t: TodoItem): string {
    return new Date(t.closeTime!).toDateString() === new Date(this.clock.now).toDateString() ? 'i dag' : 'i morgon';
  }

  status(c: LiveCoupon): string {
    if (c.finished === c.matches.length) return `slut: ${c.correctNow} rätt`;
    return c.started === 0 ? 'väntar på avspark' : `${c.correctNow} rätt, högst ${c.maxPossible}`;
  }
}
