import { Component, inject } from '@angular/core';
import { NavigationEnd, Router, RouterLink } from '@angular/router';
import { MatIconModule } from '@angular/material/icon';
import { filter } from 'rxjs';
import { HandinRecord } from '../core/models/round-draft.model';
import { ClockService } from '../core/services/clock.service';
import { HandinService } from '../core/services/handin.service';

/**
 * Väg tillbaka till en påbörjad inmatning. Behövs på alla sidor: stänger telefonen appen när man
 * byter till Svenska Spel så öppnas den på startsidan nästa gång.
 */
@Component({
  selector: 'app-handin-resume',
  standalone: true,
  imports: [RouterLink, MatIconModule],
  styles: `
    a {
      display: flex; align-items: center; gap: 10px; min-height: 48px; margin-bottom: 14px; padding: 10px 14px;
      border-radius: 14px; border: 1px solid var(--accent-line); background: var(--accent-soft);
      text-decoration: none; font-size: 0.88rem;
    }
    span { flex: 1; min-width: 0; }
    b { display: block; }
    mat-icon { color: var(--accent); flex-shrink: 0; }
  `,
  template: `
    @if (!hidden) {
      @for (r of handin.active; track r.uid) {
        <a [routerLink]="['/lamna-in', r.uid]">
          <mat-icon aria-hidden="true">checklist</mat-icon>
          <span><b>{{ isClosed(r) ? 'Oavslutad inmatning, omgången har stängt' : 'Fortsätt mata in kupongen' }}</b>
            {{ r.round.game === 'stryktipset' ? 'Stryktipset' : 'Europatipset' }} {{ r.round.drawNumber }},
            {{ r.ticked.length }} av {{ r.selections.length }} avprickade</span>
          <mat-icon aria-hidden="true">chevron_right</mat-icon>
        </a>
      }
    }
  `,
})
export class HandinResumeComponent {
  readonly handin = inject(HandinService);
  private readonly clock = inject(ClockService);
  hidden = true;

  constructor() {
    const router = inject(Router);
    router.events.pipe(filter((e): e is NavigationEnd => e instanceof NavigationEnd))
      .subscribe(e => (this.hidden = e.urlAfterRedirects.startsWith('/lamna-in')));
  }

  isClosed(r: HandinRecord): boolean {
    return new Date(r.round.closeTime).getTime() <= this.clock.now;
  }
}
