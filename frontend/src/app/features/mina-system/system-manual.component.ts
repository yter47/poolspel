import { Component, EventEmitter, Output, inject } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MatIconModule } from '@angular/material/icon';
import { Subscription } from 'rxjs';
import { Round, RoundMatch } from '../../core/models/round.model';
import { SavedSystem } from '../../core/models/saved-system.model';
import { RoundService } from '../../core/services/round.service';
import { SavedSystemService } from '../../core/services/saved-system.service';

const MAX_ROUNDS = 8;
const SIGNS = ['1', 'X', '2'];

/** Lägger in ett system som lämnades in utan att sparas. */
@Component({
  selector: 'app-system-manual',
  standalone: true,
  imports: [FormsModule, MatIconModule],
  template: `
    @if (!open) {
      <button type="button" class="btn btn-ghost btn-sm" (click)="start()">
        <mat-icon aria-hidden="true">add</mat-icon>Lägg in ett system i efterhand
      </button>
    } @else {
      <form class="panel" (ngSubmit)="save()">
        <h2 class="panel-title">Lägg in ett system i efterhand</h2>
        @if (rounds.length > 0) {
          <label><span>Omgång</span>
            <select class="field" name="round" [ngModel]="roundId" (ngModelChange)="choose($event)" [disabled]="saving">
              @for (r of rounds; track r.id) { <option [ngValue]="r.id">{{ label(r) }}</option> }
            </select></label>
        }
        @if (loading) { <p class="hint">Hämtar matcherna…</p> }
        @for (m of matches; track m.eventNumber) {
          <div class="row">
            <span class="nr">{{ m.eventNumber }}</span>
            <span class="names">{{ m.homeTeam }} – {{ m.awayTeam }}</span>
            <div class="signs" role="group" [attr.aria-label]="'Tecken i match ' + m.eventNumber">
              @for (s of signs; track s) {
                <button type="button" class="chip-btn" [class.active]="has(m, s)" [attr.aria-pressed]="has(m, s)"
                        (click)="toggle(m, s)">{{ s }}</button>
              }
            </div>
          </div>
        }
        @if (matches.length > 0) {
          <p class="sum" aria-live="polite">
            @if (missing.length === 0) { <strong>{{ rows }} {{ rows === 1 ? 'rad' : 'rader' }}, {{ rows }} kr</strong> }
            @else { {{ matches.length - missing.length }} av {{ matches.length }} matcher ifyllda }
          </p>
        }
        @if (error) { <p class="error" role="alert">{{ error }}</p> }
        <div class="actions">
          @if (matches.length > 0) {
            <button type="submit" class="btn btn-primary btn-sm" [disabled]="saving">{{ saving ? 'Sparar…' : 'Spara som spelat' }}</button>
          } @else if (error) {
            <button type="button" class="btn btn-primary btn-sm" (click)="retry()">Försök igen</button>
          }
          <button type="button" class="btn btn-ghost btn-sm" [disabled]="saving" (click)="close()">Avbryt</button>
        </div>
      </form>
    }
  `,
  styles: `
    :host { display: block; }
    label { display: flex; align-items: center; justify-content: space-between; gap: 12px; padding: 6px 0; font-size: 0.9rem; }
    .field { min-width: 0; flex: 0 1 75%; }
    .row { display: flex; align-items: center; gap: 8px; padding: 6px 0; border-top: 1px solid var(--border); }
    .nr { width: 1.6em; flex-shrink: 0; text-align: right; font-weight: 700; }
    .names { flex: 1; min-width: 0; font-size: 0.9rem; line-height: 1.25; overflow-wrap: anywhere; }
    .signs { display: flex; gap: 4px; flex-shrink: 0; }
    .signs .chip-btn { width: 44px; justify-content: center; padding: 0; }
    .btn, .chip-btn { min-height: 44px; }
    .sum { margin: 10px 0 0; }
    .error { margin: 8px 0 0; color: var(--danger); }
    .actions { display: flex; gap: 8px; margin-top: 12px; }
  `,
})
export class SystemManualComponent {
  private readonly roundService = inject(RoundService);
  private readonly systems = inject(SavedSystemService);

  @Output() saved = new EventEmitter<SavedSystem>();

  readonly signs = SIGNS;
  open = false;
  loading = false;
  saving = false;
  error: string | null = null;
  rounds: Round[] = [];
  roundId: number | null = null;
  matches: RoundMatch[] = [];
  private chosen = new Map<number, Set<string>>();
  private request?: Subscription;

  start(): void {
    this.open = true;
    this.rounds = [];
    this.roundId = null;
    this.reset();
    this.loading = true;
    this.request = this.roundService.getRounds().subscribe({
      next: all => {
        this.loading = false;
        const time = (r: Round) => new Date(r.roundDate!).getTime();
        this.rounds = all.filter(r => r.roundDate).sort((a, b) => time(b) - time(a)).slice(0, MAX_ROUNDS);
        // Oftast är det den senaste stängda omgången som glömdes
        const first = this.rounds.find(r => time(r) <= Date.now()) ?? this.rounds[0];
        if (first) this.choose(first.id);
        else this.error = 'Det finns inga omgångar i appen ännu.';
      },
      error: () => {
        this.loading = false;
        this.error = 'Omgångarna kunde inte hämtas.';
      },
    });
  }

  close(): void {
    this.request?.unsubscribe();
    this.open = false;
  }

  retry(): void {
    if (this.roundId === null) this.start();
    else this.choose(this.roundId);
  }

  choose(id: number): void {
    this.roundId = id;
    this.reset();
    this.loading = true;
    this.request = this.roundService.getMatches(id).subscribe({
      next: matches => {
        this.loading = false;
        this.matches = matches;
        if (matches.length === 0) this.error = 'Svenska Spel har inte kvar matcherna i omgången.';
      },
      error: () => {
        this.loading = false;
        this.error = 'Matcherna kunde inte hämtas från Svenska Spel.';
      },
    });
  }

  has(m: RoundMatch, sign: string): boolean {
    return this.chosen.get(m.eventNumber)?.has(sign) ?? false;
  }

  toggle(m: RoundMatch, sign: string): void {
    const set = this.chosen.get(m.eventNumber) ?? new Set<string>();
    if (!set.delete(sign)) set.add(sign);
    this.chosen.set(m.eventNumber, set);
    this.error = null;
  }

  get missing(): number[] {
    return this.matches.map(m => m.eventNumber).filter(n => !this.chosen.get(n)?.size);
  }

  get rows(): number {
    return this.matches.reduce((n, m) => n * (this.chosen.get(m.eventNumber)?.size ?? 0), 1);
  }

  label(r: Round): string {
    const day = new Date(r.roundDate!).toLocaleDateString('sv-SE', { day: 'numeric', month: 'short' });
    return `${r.gameType === 'stryktipset' ? 'Stryktipset' : 'Europatipset'} ${day}`;
  }

  save(): void {
    if (this.saving || this.roundId === null || this.matches.length === 0) return;
    if (this.missing.length > 0) {
      this.error = `Välj tecken i match ${this.missing.join(', ')}.`;
      return;
    }
    this.error = null;
    this.saving = true;
    const selections = this.matches.map(m => ({
      eventNumber: m.eventNumber, selectedOutcomes: SIGNS.filter(s => this.has(m, s)),
    }));
    this.systems.saveManual(this.roundId, selections).subscribe({
      next: system => {
        this.saving = false;
        this.open = false;
        this.saved.emit(system);
      },
      error: err => {
        this.saving = false;
        this.error = typeof err?.error === 'string' && err.status === 400 ? err.error : 'Systemet kunde inte sparas. Försök igen.';
      },
    });
  }

  private reset(): void {
    this.request?.unsubscribe();
    this.matches = [];
    this.chosen = new Map();
    this.error = null;
    this.loading = false;
  }
}
