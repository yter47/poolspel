const cache = new Map<string, number[]>();

/**
 * Oddsens chanser utan spelbolagets marginal. Samma potensmetod som ProbabilityMath.DevigPower i
 * backend: hitta k så att Σ(1/odds)^k = 1. Drar bort mer av marginalen från skrällar än från favoriter.
 * Nollor om något odds saknas.
 */
export function devig(odds: number[]): number[] {
  if (odds.some(o => !(o > 1))) return odds.map(() => 0);
  const key = odds.join();
  const known = cache.get(key);
  if (known) return known;

  const q = odds.map(o => 1 / o);
  const sumAt = (k: number) => q.reduce((s, x) => s + x ** k, 0);
  let lo = 1;
  let hi = 1;
  while (sumAt(hi) > 1 && hi < 64) hi *= 2;
  for (let i = 0; i < 60; i++) {
    const mid = (lo + hi) / 2;
    if (sumAt(mid) > 1) lo = mid;
    else hi = mid;
  }
  const total = sumAt(lo);
  const result = q.map(x => x ** lo / total);
  if (cache.size > 500) cache.clear();
  cache.set(key, result);
  return result;
}
