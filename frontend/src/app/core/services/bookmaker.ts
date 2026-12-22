import { BookmakerPrice, OddsetMatchAnalysis, OddsetSelection } from '../models/oddset.model';

export type BookmakerChoice = 'best' | string;

/** Oddset först: vid lika odds nämns det först. */
export const BOOKMAKERS: { key: string; label: string }[] = [
  { key: 'oddset', label: 'Oddset' },
  { key: 'betmgm', label: 'BetMGM' },
  { key: 'leovegas', label: 'LeoVegas' },
  { key: 'unibet', label: 'Unibet' },
  { key: 'expekt', label: 'Expekt' },
];

export function bookmakerLabel(key: string): string {
  return BOOKMAKERS.find(b => b.key === key)?.label ?? key;
}

export function pricesOf(s: OddsetSelection): BookmakerPrice[] {
  return s.prices?.length ? s.prices : [{ bookmaker: 'oddset', odds: s.odds, ev: s.ev }];
}

/** Spelet med valt bolags odds och värde ("best" = högst odds). null = bolaget har inte spelet. */
export function priced(s: OddsetSelection, choice: BookmakerChoice): OddsetSelection | null {
  const prices = pricesOf(s);
  const p = choice === 'best'
    ? prices.reduce((a, b) => (b.odds > a.odds ? b : a))
    : prices.find(x => x.bookmaker === choice);
  return p ? { ...s, odds: p.odds, ev: p.ev } : null;
}

/** Analysen som den ser ut hos valt bolag. Spel som bolaget saknar tas bort. */
export function analysisAt(a: OddsetMatchAnalysis, choice: BookmakerChoice): OddsetMatchAnalysis {
  const at = (list: OddsetSelection[]) =>
    list.map(s => priced(s, choice)).filter((s): s is OddsetSelection => !!s);
  return { ...a, candidates: at(a.candidates).sort((x, y) => y.ev - x.ev), scorers: at(a.scorers) };
}

/** Bolagens odds i en rad, högst först: "Oddset, Unibet 2,32 · BetMGM 2,25". */
export function priceLine(s: OddsetSelection, failed: string[] | null | undefined): string {
  const byOdds = new Map<number, string[]>();
  for (const { key, label } of BOOKMAKERS) {
    const p = pricesOf(s).find(x => x.bookmaker === key);
    if (p) byOdds.set(p.odds, [...(byOdds.get(p.odds) ?? []), label]);
  }
  const unknown = failed?.length ? ` · ${failed.map(bookmakerLabel).join(', ')} svarade inte` : '';
  const groups = [...byOdds].sort((a, b) => b[0] - a[0]);
  const text = (o: number) => o.toFixed(2).replace('.', ',');
  if (groups.length === 1) {
    const names = groups[0][1];
    if (unknown) return `${names.join(', ')} ${text(groups[0][0])}${unknown}`;
    return names.length > 1 ? `Samma odds hos ${names.length === BOOKMAKERS.length ? 'alla fem' : names.join(', ')}` : `Bara hos ${names[0]}`;
  }
  return groups.map(([o, names]) => `${names.join(', ')} ${text(o)}`).join(' · ') + unknown;
}
