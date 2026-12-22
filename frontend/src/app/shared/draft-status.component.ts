import { Component, ElementRef, Input, inject } from '@angular/core';
import { DatePipe } from '@angular/common';
import { MatIconModule } from '@angular/material/icon';
import { ClockService } from '../core/services/clock.service';
import { OLD_AFTER_MS, RoundDraftService } from '../core/services/round-draft.service';
import { SystemSaveService } from '../core/services/system-save.service';
import { GameDraft, PaidRequest } from '../core/models/round-draft.model';
import { GameType } from '../core/models/draw.model';
import { ago } from './time-text';

/** Vad som finns kvar för omgången, hur gammalt det är och en väg att börja om. */
@Component({
  selector: 'app-draft-status',
  standalone: true,
  imports: [DatePipe, MatIconModule],
  host: { class: 'draft-status' },
  template: `
    @if (drafts.storageFailed) {
      <div class="banner" role="alert">
        <mat-icon aria-hidden="true">save_as</mat-icon>
        <span>Webbläsarens lagring är full eller avstängd. Arbetet finns kvar när du byter flik, men försvinner om appen
          laddas om eller stängs.</span>
      </div>
    }
    @if (draft.unverified) {
      <div class="banner" role="status">
        <mat-icon aria-hidden="true">cloud_off</mat-icon>
        <span>Servern svarar inte. Utkastet för omgång {{ draft.draw?.drawNumber }} visas från den här enheten.</span>
      </div>
    }
    @if (draft.droppedRound) {
      <div class="banner" role="status">
        <mat-icon aria-hidden="true">update</mat-icon>
        <span class="grow">Ny omgång. Utkastet för omgång {{ draft.droppedRound }} gäller inte längre och är borttaget.</span>
        <button type="button" class="chip-btn" (click)="drafts.dismissDropped(game)">Okej</button>
      </div>
    }
    @if (draft.interrupted === kind) {
      <div class="banner" role="status">
        <mat-icon aria-hidden="true">sync_problem</mat-icon>
        <span class="grow">{{ kind === 'analysis' ? 'Analysen' : 'Optimeringen' }} avbröts innan svaret kom fram.
          Servern kan ha hunnit klart. Då kostar ett nytt försök inom ungefär en halvtimme normalt inget extra,
          annars görs en ny Claude-analys.</span>
        <button type="button" class="chip-btn" (click)="drafts.dismissInterrupted(game)">Okej</button>
      </div>
    }

    @if (drafts.hasWork(game) && quiet && oldest !== null) {
      <p class="banner">Förslaget är från {{ oldest | date:'EEE d MMM, HH:mm':'':'sv' }}. Odds och folkets spel kan ha ändrats sedan dess.</p>
    }
    @if (drafts.hasWork(game) && !quiet) {
      <section class="panel draft-line" aria-label="Sparat arbete för omgången">
        <div class="tags">
          <span class="tag">Omgång {{ draft.draw?.drawNumber }}</span>
          @if (draft.analysis; as a) {
            <span class="tag" [class.warn]="isOld(a.at)">
              <mat-icon aria-hidden="true">{{ isOld(a.at) ? 'history' : 'insights' }}</mat-icon>Analys {{ ago(a.at) }}
            </span>
          }
          @if (drafts.lockCount(game); as n) {
            <span class="tag ai"><mat-icon aria-hidden="true">lock</mat-icon>{{ n }} {{ n === 1 ? 'låst match' : 'låsta matcher' }}</span>
          }
          @if (draft.system; as s) {
            <span class="tag" [class.warn]="isOld(s.at)">
              <mat-icon aria-hidden="true">{{ isOld(s.at) ? 'history' : 'auto_awesome' }}</mat-icon>
              {{ saves.savedId(s.uid) === null ? 'Osparat system' : 'Sparat system' }} {{ ago(s.at) }}
            </span>
          }
        </div>
        @if (!confirming) {
          <button type="button" class="chip-btn" [disabled]="draft.analyzing || draft.optimizing" (click)="ask()">
            <mat-icon aria-hidden="true">restart_alt</mat-icon>Börja om
          </button>
        }
        @if (oldest !== null) {
          <p class="control-note old-note">
            {{ kind === 'analysis' ? 'Analysen' : 'Systemet' }} är från {{ oldest | date:'EEE d MMM, HH:mm':'':'sv' }}.
            Odds och folkets spel kan ha ändrats sedan dess.
          </p>
        }
        @if (confirming) {
          <div class="confirm" role="group" aria-label="Börja om?">
            <p>Ta bort analysen, låsta tecken, inställningar och det byggda systemet för omgången?
              En ny analys kan kosta pengar. Det som finns i Mina system ligger kvar.</p>
            <button type="button" class="btn btn-ghost btn-sm" (click)="startOver()">Ja, börja om</button>
            <button type="button" class="btn btn-ghost btn-sm" data-first (click)="cancel()">Behåll</button>
          </div>
        }
      </section>
    }
  `,
})
export class DraftStatusComponent {
  readonly drafts = inject(RoundDraftService);
  readonly saves = inject(SystemSaveService);
  private readonly clock = inject(ClockService);
  private readonly host: ElementRef<HTMLElement> = inject(ElementRef);

  /** Sidan som visas: styr vilken ålder och vilket avbrott som nämns. */
  @Input({ required: true }) kind!: PaidRequest;
  /** Visa bara det som behöver uppmärksamhet, inte vad som finns sparat. */
  @Input() quiet = false;
  @Input({ required: true }) set forGame(game: GameType) {
    this.game = game;
    this.confirming = false;
  }

  game: GameType = 'stryktipset';
  confirming = false;

  get draft(): GameDraft {
    return this.drafts.of(this.game);
  }

  /** Tiden för sidans innehåll om det är gammalt, annars null. */
  get oldest(): number | null {
    const at = (this.kind === 'analysis' ? this.draft.analysis : this.draft.system)?.at;
    return at !== undefined && this.isOld(at) ? at : null;
  }

  isOld(at: number): boolean {
    return this.clock.now - at >= OLD_AFTER_MS;
  }

  ago(at: number): string {
    return ago(at, this.clock.now);
  }

  ask(): void {
    this.confirming = true;
    this.focus('[data-first]');
  }

  cancel(): void {
    this.confirming = false;
    this.focus('.draft-line .chip-btn');
  }

  startOver(): void {
    this.confirming = false;
    this.drafts.startOver(this.game);
  }

  private focus(selector: string): void {
    setTimeout(() => this.host.nativeElement.querySelector<HTMLElement>(selector)?.focus());
  }
}
