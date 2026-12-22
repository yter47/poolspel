/** "nyss", "4 min sedan", "2 h sedan", "3 d sedan". */
export function ago(at: number, now: number): string {
  const min = Math.floor((now - at) / 60_000);
  if (min < 1) return 'nyss';
  if (min < 60) return `${min} min sedan`;
  if (min < 48 * 60) return `${Math.floor(min / 60)} h sedan`;
  return `${Math.floor(min / 1440)} d sedan`;
}

/** "Stänger om 1 d 4 h", "Stänger om 2 h 15 min" eller "Stängd". */
export function countdown(closeTime: string, now: number): string {
  const ms = new Date(closeTime).getTime() - now;
  if (Number.isNaN(ms)) return '';
  if (ms <= 0) return 'Stängd';
  const min = Math.floor(ms / 60_000);
  const d = Math.floor(min / 1440);
  const h = Math.floor((min % 1440) / 60);
  const m = min % 60;
  if (d > 0) return `Stänger om ${d} d ${h} h`;
  if (h > 0) return `Stänger om ${h} h ${m} min`;
  return min < 1 ? 'Stänger om mindre än en minut' : `Stänger om ${m} min`;
}
