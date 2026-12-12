import { useState, type KeyboardEvent, type PointerEvent } from 'react';
import { segments, ticks, timeTicks } from './chart';
import { ranges, type RangeKey, type Series } from './queries';

const width = 720;
const height = 260;
const margin = { top: 12, right: 12, bottom: 28, left: 48 };
const number = new Intl.NumberFormat('en-GB', { maximumFractionDigits: 1 });

/** Average power per interval. Intervals without data stay empty; they are not drawn as zero. */
export function PowerChart({ series, range }: { series: Series; range: RangeKey }) {
  const [selected, setSelected] = useState<number | null>(null);
  const { widthMs, interval, label } = ranges[range];
  const daily = interval === '1d';
  // Daily intervals are UTC days, so showing them in another zone would name the wrong day.
  const zone = daily ? 'UTC' : Intl.DateTimeFormat().resolvedOptions().timeZone;
  const tickFormat = new Intl.DateTimeFormat('en-GB', {
    timeZone: zone,
    ...(range === '24h' ? { hour: '2-digit', minute: '2-digit' } : { day: 'numeric', month: 'short' }),
  });
  const pointFormat = new Intl.DateTimeFormat('en-GB', { timeZone: zone, dateStyle: 'medium', ...(daily ? {} : { timeStyle: 'short' }) });

  const { points } = series;
  const [start, end] = [Date.parse(series.from), Date.parse(series.to)];
  const yTicks = ticks(Math.max(...points.map((point) => point.average)));
  const x = (at: string) => margin.left + ((Date.parse(at) - start) / (end - start)) * (width - margin.left - margin.right);
  const y = (value: number) => height - margin.bottom - (value / yTicks.at(-1)!) * (height - margin.top - margin.bottom);
  const xTicks = timeTicks(start, end, range);
  const active = selected === null ? undefined : points[selected];

  function follow(event: PointerEvent<SVGSVGElement>) {
    const box = event.currentTarget.getBoundingClientRect();
    const position = ((event.clientX - box.left) / box.width) * width;
    const distances = points.map((point) => Math.abs(x(point.at) - position));
    setSelected(distances.indexOf(Math.min(...distances)));
  }

  function step(event: KeyboardEvent) {
    const move = { ArrowLeft: -1, ArrowRight: 1 }[event.key];
    if (move) {
      event.preventDefault();
      setSelected((current) => Math.min(points.length - 1, Math.max(0, (current ?? (move > 0 ? -1 : points.length)) + move)));
    }
  }

  return (
    <figure className="chart">
      <figcaption>
        Average power in {series.unit}, per {daily ? 'day' : 'hour'}. Times in {zone}.
      </figcaption>
      <svg
        viewBox={`0 0 ${width} ${height}`}
        role="img"
        aria-label={`Average power over the last ${label}. Use the left and right arrow keys to read values, or open the table below.`}
        tabIndex={0}
        onPointerMove={follow}
        onPointerLeave={() => setSelected(null)}
        onKeyDown={step}
        onBlur={() => setSelected(null)}
      >
        {yTicks.map((value) => (
          <g key={value}>
            <line className="grid" x1={margin.left} x2={width - margin.right} y1={y(value)} y2={y(value)} />
            <text x={margin.left - 8} y={y(value)} textAnchor="end" dominantBaseline="middle">
              {number.format(value)}
            </text>
          </g>
        ))}
        {xTicks.map((at) => (
          <text key={at} x={x(at)} y={height - 8} textAnchor="middle">
            {tickFormat.format(new Date(at))}
          </text>
        ))}
        {active && <line className="crosshair" x1={x(active.at)} x2={x(active.at)} y1={margin.top} y2={height - margin.bottom} />}
        {segments(points, widthMs).map((segment) =>
          segment.length === 1 ? (
            <circle key={segment[0]!.at} className="dot" cx={x(segment[0]!.at)} cy={y(segment[0]!.average)} r={4} />
          ) : (
            <polyline key={segment[0]!.at} className="series" points={segment.map((point) => `${x(point.at)},${y(point.average)}`).join(' ')} />
          ),
        )}
        {active && <circle className="dot" cx={x(active.at)} cy={y(active.average)} r={5} />}
      </svg>
      <p className="readout" aria-live="polite">
        {active ? (
          <>
            <strong>
              {number.format(active.average)} {series.unit}
            </strong>{' '}
            {pointFormat.format(new Date(active.at))}, between {number.format(active.minimum)} and {number.format(active.maximum)} {series.unit}
          </>
        ) : (
          'Point at the chart to read a value.'
        )}
      </p>
      <details>
        <summary>Show as a table</summary>
        <div className="table-scroll">
          <table>
            <thead>
              <tr>
                <th scope="col">{daily ? 'Day (UTC)' : 'Hour from'}</th>
                <th scope="col">Average ({series.unit})</th>
                <th scope="col">Lowest</th>
                <th scope="col">Highest</th>
                <th scope="col">Readings</th>
              </tr>
            </thead>
            <tbody>
              {points.map((point) => (
                <tr key={point.at}>
                  <td>{pointFormat.format(new Date(point.at))}</td>
                  <td>{number.format(point.average)}</td>
                  <td>{number.format(point.minimum)}</td>
                  <td>{number.format(point.maximum)}</td>
                  <td>{point.count}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </details>
    </figure>
  );
}
