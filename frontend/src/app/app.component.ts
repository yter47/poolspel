import { Component, inject } from '@angular/core';
import { SwUpdate, VersionReadyEvent } from '@angular/service-worker';
import { MatSnackBar } from '@angular/material/snack-bar';
import { filter } from 'rxjs';
import { DatePipe } from '@angular/common';
import { NavigationEnd, Router, RouterOutlet, RouterLink, RouterLinkActive } from '@angular/router';
import { MatIconModule, MatIconRegistry } from '@angular/material/icon';
import { ClockService } from './core/services/clock.service';
import { HandinResumeComponent } from './shared/handin-resume.component';
import { TodoComponent } from './shared/todo.component';

interface NavItem {
  path: string;
  icon: string;
  label: string;
  short: string;
}

const PAGES: [string, number][] = [
  ['/live', 376], ['/analysis', 380], ['/system', 381], ['/lamna-in', 382], ['/mina-system', 383], ['/oddset/dagbok', 391], ['/oddset', 390],
];

@Component({
  selector: 'app-root',
  standalone: true,
  imports: [DatePipe, RouterOutlet, RouterLink, RouterLinkActive, MatIconModule, HandinResumeComponent, TodoComponent],
  templateUrl: './app.component.html',
})
export class AppComponent {
  readonly clock = inject(ClockService);
  /** Sidnumret uppe till vänster, som på text-tv. */
  page = 377;

  readonly nav: NavItem[] = [
    { path: '/draws', icon: 'sports_soccer', label: 'Omgång', short: 'Omgång' },
    { path: '/analysis', icon: 'insights', label: 'Värdeanalys', short: 'Analys' },
    { path: '/system', icon: 'auto_awesome', label: 'System', short: 'System' },
    { path: '/mina-system', icon: 'bookmarks', label: 'Mina system', short: 'Mina' },
    { path: '/oddset', icon: 'confirmation_number', label: 'Oddset', short: 'Oddset' },
  ];

  constructor() {
    inject(Router).events.pipe(filter((e): e is NavigationEnd => e instanceof NavigationEnd)).subscribe(e => {
      const path = e.urlAfterRedirects.split(/[?#]/)[0];
      this.page = PAGES.find(([prefix]) => path.startsWith(prefix))?.[1] ?? 377;
    });

    // Rundade ikoner passar den mjukare stilen
    inject(MatIconRegistry).setDefaultFontSetClass('material-icons-round');

    // Ny version byggd? Erbjud omladdning i stället för att ladda om mitt i en analys.
    const updates = inject(SwUpdate);
    const snackBar = inject(MatSnackBar);
    if (updates.isEnabled) {
      updates.versionUpdates
        .pipe(filter((e): e is VersionReadyEvent => e.type === 'VERSION_READY'))
        .subscribe(() => {
          snackBar.open('En ny version av PoolSpel finns', 'Uppdatera')
            .onAction()
            .subscribe(() => document.location.reload());
        });
    }
  }
}
