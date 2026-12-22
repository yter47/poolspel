import { Injectable } from '@angular/core';
import { Subject } from 'rxjs';

/** Gemensam klocka för nedräkningar och "x min sedan". Går var halvminut och när appen visas igen. */
@Injectable({ providedIn: 'root' })
export class ClockService {
  now = Date.now();
  /** true = appen kom just fram igen efter att ha legat i bakgrunden. */
  readonly ticks = new Subject<boolean>();

  constructor() {
    const tick = (returned: boolean) => {
      this.now = Date.now();
      this.ticks.next(returned);
    };
    setInterval(() => tick(false), 30_000);
    document.addEventListener('visibilitychange', () => {
      if (document.visibilityState === 'visible') tick(true);
    });
  }
}
