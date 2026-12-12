import type { RangeKey, SeriesPoint } from './queries';

/** Splits a series wherever an interval is missing, so a line never bridges a gap. */
export function segments(points: SeriesPoint[], widthMs: number): SeriesPoint[][] {
  const result: SeriesPoint[][] = [];
  for (const point of points) {
    const current = result.at(-1);
    const previous = current?.at(-1);
    if (current && previous && Date.parse(point.at) - Date.parse(previous.at) === widthMs) {
      current.push(point);
    } else {
      result.push([point]);
    }
  }
  return result;
}

/** Round tick values from zero to at least the maximum. */
export function ticks(maximum: number): number[] {
  if (maximum <= 0) {
    return [0, 1];
  }
  const magnitude = 10 ** Math.floor(Math.log10(maximum / 4));
  const step = [1, 2, 2.5, 5, 10].map((factor) => factor * magnitude).find((candidate) => candidate * 4 >= maximum)!;
  return Array.from({ length: Math.ceil(maximum / step) + 1 }, (_, index) => index * step);
}

/** Evenly spaced times to label: every fourth hour, each midnight, or every fifth UTC day. */
export function timeTicks(start: number, end: number, range: RangeKey): string[] {
  const hour = 3_600_000;
  const labelled: Record<RangeKey, (time: Date) => boolean> = {
    '24h': (time) => time.getHours() % 4 === 0,
    '7d': (time) => time.getHours() === 0,
    '30d': (time) => time.getUTCHours() === 0 && (time.getTime() / (24 * hour)) % 5 === 0,
  };
  // Half an hour steps reach local full hours in zones that are offset by thirty minutes.
  const result: string[] = [];
  for (let time = Math.ceil(start / hour) * hour; time < end; time += hour / 2) {
    const date = new Date(time);
    if (date.getMinutes() === 0 && labelled[range](date)) {
      result.push(date.toISOString());
    }
  }
  return result;
}
