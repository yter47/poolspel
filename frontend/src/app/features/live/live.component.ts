import { Component, inject } from '@angular/core';
import { DatePipe, DecimalPipe } from '@angular/common';
import { RouterLink } from '@angular/router';
import { LiveCoupon, LiveMatch } from '../../core/models/live.model';
import { LiveService } from '../../core/services/live.service';

/** Sida 376: den spelade kupongen medan matcherna pågår. */
@Component({
  selector: 'app-live',
  standalone: true,
  imports: [DatePipe, DecimalPipe, RouterLink],
  templateUrl: './live.component.html',
  styleUrl: './live.component.scss',
})
export class LiveComponent {
  readonly live = inject(LiveService);
  readonly signs = ['1', 'X', '2'];

  gameLabel(c: LiveCoupon): string {
    return c.game === 'stryktipset' ? 'Stryktipset' : 'Europatipset';
  }

  done(c: LiveCoupon): boolean {
    return c.finished === c.matches.length;
  }

  hit(m: LiveMatch): boolean {
    return m.sign !== null && m.selected.includes(m.sign);
  }

  /** hit = rätt just nu, spare = gardering bredvid ett rätt tecken, miss = matchen är fel just nu, wait = ingen ställning än. */
  signClass(m: LiveMatch, sign: string): string {
    if (!m.selected.includes(sign)) return m.sign === sign ? 'now' : '';
    return m.sign === null ? 'wait' : m.sign === sign ? 'hit' : this.hit(m) ? 'spare' : 'miss';
  }

  /** Tiden före match, källans text om något är ovanligt. */
  note(m: LiveMatch): string | null {
    return m.status && m.status !== 'Inte startat' ? m.status : null;
  }

  describe(m: LiveMatch): string {
    const score = m.homeScore !== null ? `${m.homeScore}–${m.awayScore}, ` : '';
    const state = m.sign === null ? '' : this.hit(m) ? (m.state === 'finished' ? ', rätt' : ', rätt just nu')
      : m.state === 'finished' ? ', fel' : ', fel just nu';
    return `${score}du har ${m.selected.join(' ')}${state}`;
  }
}
