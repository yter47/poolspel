import { CouponLeg } from '../models/oddset.model';

export interface CouponRow {
  legs: CouponLeg[];
  odds: number;
}

export interface CouponSummary {
  rows: CouponRow[];
  totalStake: number;
  maxWin: number;
  /** Förväntad återbetalning i kronor. */
  expectedReturn: number;
  /** Förväntad vinst/förlust i kronor (återbetalning − insats). */
  expectedProfit: number;
  /** Chans att minst en rad går in. */
  anyRowHits: number;
  /** Chans att få tillbaka mer än insatsen. */
  profitChance: number;
}

/** Namn på spelformen för k matcher per rad. */
export function sizeLabel(k: number): string {
  switch (k) {
    case 1: return 'Singlar';
    case 2: return 'Dubblar';
    case 3: return 'Tripplar';
    default: return `${k}-kombinationer`;
  }
}

export function binomial(n: number, k: number): number {
  if (k < 0 || k > n) return 0;
  let r = 1;
  for (let i = 1; i <= k; i++) r = (r * (n - k + i)) / i;
  return Math.round(r);
}

function combinations<T>(items: T[], k: number): T[][] {
  const out: T[][] = [];
  const pick = (start: number, acc: T[]) => {
    if (acc.length === k) { out.push([...acc]); return; }
    for (let i = start; i < items.length; i++) {
      acc.push(items[i]);
      pick(i + 1, acc);
      acc.pop();
    }
  };
  pick(0, []);
  return out;
}

/**
 * Räknar ut ett system: alla rader för de valda storlekarna (t.ex. alla dubblar och tripplar).
 * Matcherna antas oberoende. Förväntat värde per rad = insats × Π(1 + evᵢ), vilket också
 * räknar "pengarna tillbaka vid oavgjort" rätt. Chanserna räknas exakt över alla 2ⁿ utfall.
 */
export function summarize(legs: CouponLeg[], sizes: number[], stake: number): CouponSummary {
  const rows: CouponRow[] = [];
  for (const k of [...sizes].sort((a, b) => a - b)) {
    for (const combo of combinations(legs, k)) {
      rows.push({ legs: combo, odds: combo.reduce((o, l) => o * l.selection.odds, 1) });
    }
  }

  const totalStake = rows.length * stake;
  const maxWin = rows.reduce((s, r) => s + r.odds * stake, 0);
  const expectedReturn = rows.reduce((s, r) => s + stake * r.legs.reduce((m, l) => m * (1 + l.ev), 1), 0);

  // Exakt fördelning över vilka matcher som går in (högst 2⁸ = 256 fall)
  let anyRowHits = 0;
  let profitChance = 0;
  if (rows.length > 0) {
    const index = new Map(legs.map((l, i) => [l.eventId, i]));
    const rowMasks = rows.map(r => r.legs.reduce((m, l) => m | (1 << index.get(l.eventId)!), 0));
    for (let mask = 0; mask < 1 << legs.length; mask++) {
      let p = 1;
      legs.forEach((l, i) => (p *= mask & (1 << i) ? l.probability : 1 - l.probability));
      let ret = 0;
      rows.forEach((r, i) => { if ((rowMasks[i] & mask) === rowMasks[i]) ret += r.odds * stake; });
      if (ret > 0) anyRowHits += p;
      if (ret > totalStake) profitChance += p;
    }
  }

  return {
    rows,
    totalStake,
    maxWin,
    expectedReturn,
    expectedProfit: expectedReturn - totalStake,
    anyRowHits,
    profitChance,
  };
}
