import { Component, Input, inject } from '@angular/core';
import { Router } from '@angular/router';
import { SegmentOption, SegmentedComponent } from '../../shared/segmented.component';

/** Växlar mellan att bygga en kupong och dagboken. */
@Component({
  selector: 'app-oddset-nav',
  standalone: true,
  imports: [SegmentedComponent],
  template: `<app-segmented [options]="options" [value]="active" ariaLabel="Oddset" (valueChange)="go($event)" />`,
})
export class OddsetNavComponent {
  private readonly router = inject(Router);
  @Input() active: 'build' | 'diary' = 'build';

  readonly options: SegmentOption[] = [{ value: 'build', label: 'Bygg kupong' }, { value: 'diary', label: 'Speldagbok' }];

  go(view: string): void {
    void this.router.navigateByUrl(view === 'diary' ? '/oddset/dagbok' : '/oddset');
  }
}
