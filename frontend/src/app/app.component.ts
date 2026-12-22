import { Component, inject } from '@angular/core';
import { SwUpdate, VersionReadyEvent } from '@angular/service-worker';
import { MatSnackBar } from '@angular/material/snack-bar';
import { filter } from 'rxjs';
import { RouterOutlet, RouterLink, RouterLinkActive } from '@angular/router';
import { MatIconModule, MatIconRegistry } from '@angular/material/icon';
import { HandinResumeComponent } from './shared/handin-resume.component';

interface NavItem {
  path: string;
  icon: string;
  label: string;
  short: string;
}

@Component({
  selector: 'app-root',
  standalone: true,
  imports: [RouterOutlet, RouterLink, RouterLinkActive, MatIconModule, HandinResumeComponent],
  templateUrl: './app.component.html',
})
export class AppComponent {
  readonly nav: NavItem[] = [
    { path: '/draws', icon: 'sports_soccer', label: 'Omgång', short: 'Omgång' },
    { path: '/analysis', icon: 'insights', label: 'Värdeanalys', short: 'Analys' },
    { path: '/system', icon: 'auto_awesome', label: 'System', short: 'System' },
    { path: '/mina-system', icon: 'bookmarks', label: 'Mina system', short: 'Mina' },
    { path: '/oddset', icon: 'confirmation_number', label: 'Oddset', short: 'Oddset' },
  ];

  constructor() {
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
