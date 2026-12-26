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
  /** Chans att minst en rad går in med vinst. Bara insatsen tillbaka räknas inte. */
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
 * Chansen att spelet vinner. För "pengarna tillbaka vid oavgjort" är probability chansen att inte
 * förlora, alltså vinst + oavgjort. Då följer vinsten av ev = vinst × odds + oavgjort − 1.
 */
export function winChance(l: Pick<CouponLeg, 'selection' | 'probability' | 'ev'>): number {
  const { kind, odds } = l.selection;
  if (kind !== 'dnb' || odds <= 1) return l.probability;
  return Math.min(l.probability, Math.max(0, (l.ev + 1 - l.probability) / (odds - 1)));
}

/**
 * Går igenom alla utfall: vinst (odds), insatsen tillbaka (1) och förlust (0) per spel, högst 3⁸ fall.
 * sums[k] = summan över alla rader med k spel, så att raderna inte behöver räknas en och en.
 */
function chances(legs: CouponLeg[], sizes: Set<number>, rowCount: number): { anyRowHits: number; profitChance: number } {
  const smallest = Math.min(...sizes);
  let anyRowHits = 0;
  let profitChance = 0;
  const visit = (i: number, p: number, won: number, alive: number, sums: number[]): void => {
    if (p === 0) return;
    if (i === legs.length) {
      if (won > 0 && alive >= smallest) anyRowHits += p;
      const paid = sums.reduce((sum, v, k) => (sizes.has(k) ? sum + v : sum), 0);
      if (paid > rowCount + 1e-9) profitChance += p;
      return;
    }
    const win = winChance(legs[i]);
    const withLeg = (m: number) => sums.map((v, k) => (k > 0 ? v + m * sums[k - 1] : v));
    visit(i + 1, p * win, won + 1, alive + 1, withLeg(legs[i].selection.odds));
    visit(i + 1, p * (legs[i].probability - win), won, alive + 1, withLeg(1));
    visit(i + 1, p * (1 - legs[i].probability), won, alive, sums);
  };
  if (rowCount > 0) visit(0, 1, 0, 0, [1, ...legs.map(() => 0)]);
  return { anyRowHits, profitChance };
}

/**
 * Räknar ut ett system: alla rader för de valda storlekarna (t.ex. alla dubblar och tripplar).
 * Matcherna antas oberoende. Förväntat värde per rad = insats × Π(1 + evᵢ), vilket också
 * räknar "pengarna tillbaka vid oavgjort" rätt. Chanserna räknas exakt över alla utfall.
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

  const { anyRowHits, profitChance } = chances(legs, new Set(sizes), rows.length);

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
