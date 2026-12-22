import { Injectable } from '@angular/core';

/**
 * localStorage som aldrig kastar. När lagringen är full eller blockerad fortsätter appen
 * med det som finns i minnet, och `failed` gör att det går att säga till användaren.
 */
@Injectable({ providedIn: 'root' })
export class LocalStoreService {
  /** Nycklar vars senaste värde inte kunde sparas. */
  private readonly unsaved = new Set<string>();

  get failed(): boolean {
    return this.unsaved.size > 0;
  }

  read(key: string): unknown {
    try {
      const raw = localStorage.getItem(key);
      return raw === null ? null : JSON.parse(raw);
    } catch {
      return null;
    }
  }

  write(key: string, value: unknown): void {
    const json = JSON.stringify(value);
    try {
      try {
        localStorage.setItem(key, json);
      } catch {
        // Fullt: ta bort det gamla värdet först. Hellre inget än ett inaktuellt värde efter omladdning.
        localStorage.removeItem(key);
        localStorage.setItem(key, json);
      }
      this.unsaved.delete(key);
    } catch {
      this.unsaved.add(key);
    }
  }

  remove(key: string): void {
    this.unsaved.delete(key);
    try {
      localStorage.removeItem(key);
    } catch { /* blockerad lagring: då finns inget att ta bort */ }
  }
}
