import { useLatest } from './queries';

export const measurementNames: Record<string, string> = {
  powerW: 'Power',
  energyWh: 'Energy',
  voltageV: 'Voltage',
  temperatureC: 'Temperature',
  humidityPct: 'Humidity',
};

const time = new Intl.DateTimeFormat('en-GB', { dateStyle: 'medium', timeStyle: 'short' });
const number = new Intl.NumberFormat('en-GB', { maximumFractionDigits: 1 });

/** The newest measurements, always with their time and marked when they are old (FE-TEL-001, FE-TEL-002). */
export function LatestReading({ deviceId, only }: { deviceId: string; only?: string }) {
  const latest = useLatest(deviceId);

  if (latest.isPending) {
    return <p className="hint">Loading measurements…</p>;
  }
  if (latest.isError && !latest.data) {
    return <p className="hint">Measurements could not be loaded.</p>;
  }
  if (!latest.data?.observedAt) {
    return <p className="hint">No measurements yet.</p>;
  }

  const { measurements, observedAt, isStale } = latest.data;
  const shown = only ? measurements.filter((measurement) => measurement.name === only) : measurements;
  return (
    <>
      <dl className="stats">
        {shown.map(({ name, value, unit }) => (
          <div key={name}>
            <dt>{measurementNames[name] ?? name}</dt>
            <dd>
              {number.format(value)} {unit}
            </dd>
          </div>
        ))}
      </dl>
      <p className="hint">
        {isStale && <strong className="stale">Stale</strong>} Measured <time dateTime={observedAt}>{time.format(new Date(observedAt))}</time>
      </p>
    </>
  );
}
