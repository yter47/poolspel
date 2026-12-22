import { Component, ElementRef, Input, OnInit, inject } from '@angular/core';
import { CurrencyPipe, DatePipe, DecimalPipe } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { MatIconModule } from '@angular/material/icon';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { HandinRecord } from '../../core/models/round-draft.model';
import { MatchSelection } from '../../core/models/system.model';
import { HandinService } from '../../core/services/handin.service';
import { LocalStoreService } from '../../core/services/local-store.service';
import { RoundDraftService } from '../../core/services/round-draft.service';
import { DeadlineComponent } from '../../shared/deadline.component';
import { SegmentOption, SegmentedComponent } from '../../shared/segmented.component';

/** Visar ett system stort, några matcher i taget, medan det matas in hos Svenska Spel. */
@Component({
  selector: 'app-handin',
  standalone: true,
  imports: [
    CurrencyPipe, DatePipe, DecimalPipe, FormsModule, RouterLink, MatIconModule, MatSnackBarModule,
    DeadlineComponent, SegmentedComponent,
  ],
  templateUrl: './handin.component.html',
  styleUrl: './handin.component.scss',
})
export class HandinComponent implements OnInit {
  private readonly handin = inject(HandinService);
  private readonly drafts = inject(RoundDraftService);
  private readonly router = inject(Router);
  private readonly snackBar = inject(MatSnackBar);
  private readonly host: ElementRef<HTMLElement> = inject(ElementRef);
  readonly store = inject(LocalStoreService);

  /** Nyckeln i adressen, så att en omladdning hamnar på samma kupong. */
  @Input() uid = '';

  readonly signs = ['1', 'X', '2'];
  readonly sizeOptions: SegmentOption[] = [{ value: '1', label: 'En' }, { value: '3', label: 'Tre' }];
  busy = false;
  error = '';
  confirmingStop = false;

  ngOnInit(): void {
    const record = this.record;
    if (!record || record.playedAt !== null) return;
    if (!this.savedId && !record.name) {
      this.handin.update(this.uid, { name: `${this.gameLabel} ${record.round.drawNumber}, ${record.totalRows} rader` });
    }
    // Spelstoppet kan ha flyttats sedan systemet sparades
    const { game, drawNumber } = record.round;
    this.drafts.check(game).subscribe({
      next: draw => {
        const current = this.record;
        if (current && draw.drawNumber === drawNumber && draw.closeTime !== current.round.closeTime) {
          this.handin.update(this.uid, { round: { ...current.round, closeTime: draw.closeTime } });
        }
      },
      error: () => {},
    });
  }

  get record(): HandinRecord | undefined {
    return this.handin.find(this.uid);
  }

  get savedId(): number | null {
    return this.record ? this.handin.savedIdOf(this.record) : null;
  }

  get gameLabel(): string {
    return this.record?.round.game === 'europatipset' ? 'Europatipset' : 'Stryktipset';
  }

  /** Matcherna uppdelade i steg. Resten sprids ut, så att 13 matcher blir 3-3-3-2-2 och inte 3-3-3-3-1. */
  groups(r: HandinRecord): MatchSelection[][] {
    const count = Math.ceil(r.selections.length / r.size);
    const base = Math.floor(r.selections.length / count);
    const extra = r.selections.length % count;
    const result: MatchSelection[][] = [];
    let start = 0;
    for (let i = 0; i < count; i++) {
      const end = start + base + (i < extra ? 1 : 0);
      result.push(r.selections.slice(start, end));
      start = end;
    }
    return result;
  }

  /** Steget som visas; -1 = avslutningen. */
  step(r: HandinRecord): number {
    return r.at === 'end' ? -1 : Math.max(0, this.groups(r).findIndex(g => g.some(s => s.eventNumber === r.at)));
  }

  groupTitle(group: MatchSelection[]): string {
    const first = group[0].eventNumber;
    const last = group[group.length - 1].eventNumber;
    return first === last ? `Match ${first}` : `Match ${first}–${last}`;
  }

  isTicked(r: HandinRecord, eventNumber: number): boolean {
    return r.ticked.includes(eventNumber);
  }

  allTicked(r: HandinRecord, group: MatchSelection[]): boolean {
    return group.every(s => r.ticked.includes(s.eventNumber));
  }

  missing(r: HandinRecord): number[] {
    return r.selections.map(s => s.eventNumber).filter(nr => !r.ticked.includes(nr));
  }

  kind(sel: MatchSelection): string {
    return sel.selectedOutcomes.length === 3 ? 'Hel' : sel.selectedOutcomes.length === 2 ? 'Halv' : 'Spik';
  }

  signsText(sel: MatchSelection): string {
    const chosen = this.signs.filter(s => sel.selectedOutcomes.includes(s));
    const kind = { Hel: 'helgardering', Halv: 'halvgardering', Spik: 'spik' }[this.kind(sel)];
    return `Tecken ${chosen.join(' ')}, ${kind}`;
  }

  toggle(r: HandinRecord, eventNumber: number): void {
    const ticked = this.isTicked(r, eventNumber)
      ? r.ticked.filter(nr => nr !== eventNumber)
      : [...r.ticked, eventNumber].sort((a, b) => a - b);
    this.handin.update(r.uid, { ticked });
  }

  /** Prickar av det som visas och går vidare till nästa steg. */
  next(r: HandinRecord): void {
    const groups = this.groups(r);
    const step = this.step(r);
    const ticked = [...new Set([...r.ticked, ...groups[step].map(s => s.eventNumber)])].sort((a, b) => a - b);
    this.handin.update(r.uid, { ticked, at: groups[step + 1]?.[0].eventNumber ?? 'end' });
    this.focusTitle();
  }

  back(r: HandinRecord): void {
    const groups = this.groups(r);
    const step = this.step(r);
    const target = step === -1 ? groups.length - 1 : step - 1;
    this.goTo(r, groups[target][0].eventNumber);
  }

  goTo(r: HandinRecord, at: number | 'end'): void {
    this.handin.update(r.uid, { at });
    this.focusTitle();
  }

  setSize(r: HandinRecord, size: string): void {
    this.handin.update(r.uid, { size: Number(size) });
  }

  setName(r: HandinRecord, name: string): void {
    this.handin.update(r.uid, { name });
  }

  markPlayed(r: HandinRecord): void {
    const name = r.name.trim();
    if (this.busy || !name) return;
    this.busy = true;
    this.error = '';
    this.handin.markPlayed(r.uid, name).subscribe({
      next: () => {
        this.busy = false;
        this.focusTitle();
      },
      error: () => {
        this.busy = false;
        this.error = this.savedId === null
          ? 'Kunde inte spara systemet. Avprickningen ligger kvar, så försök igen.'
          : 'Systemet är sparat, men kunde inte markeras som spelat. Försök igen, eller markera det i Mina system.';
      },
    });
  }

  askStop(): void {
    this.confirmingStop = true;
    this.focus('[data-first]');
  }

  cancelStop(): void {
    this.confirmingStop = false;
    this.focus('.stop');
  }

  stop(r: HandinRecord): void {
    this.handin.remove(r.uid);
    this.router.navigateByUrl(r.uid.startsWith('sparat-') ? '/mina-system' : '/system');
    this.snackBar.open('Inmatningen är borttagen', undefined, { duration: 3000 });
  }

  private focusTitle(): void {
    this.focus('.step-title');
  }

  private focus(selector: string): void {
    setTimeout(() => this.host.nativeElement.querySelector<HTMLElement>(selector)?.focus());
  }
}
