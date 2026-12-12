import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { Link, useParams } from 'react-router';
import { api, unwrap } from '../../api/client';
import { Notice } from '../../components/Form';
import { LatestReading } from './LatestReading';
import { PowerChart } from './PowerChart';
import { ranges, usePowerSeries, type RangeKey } from './queries';

export function DevicePage() {
  const { deviceId = '' } = useParams();
  const device = useQuery({
    queryKey: ['devices', deviceId],
    queryFn: ({ signal }) => unwrap(api.GET('/api/v1/devices/{deviceId}', { params: { path: { deviceId } }, signal })),
  });

  if (device.isPending) {
    return <p role="status">Loading device…</p>;
  }
  if (device.isError) {
    return (
      <>
        <h1>Device</h1>
        <Notice kind="error">This device could not be loaded.</Notice>
        <p>
          <Link to="/devices">Back to devices</Link>
        </p>
      </>
    );
  }

  return (
    <>
      <p>
        <Link to="/devices">Back to devices</Link>
      </p>
      <h1>{device.data.name}</h1>
      <h2>Latest measurements</h2>
      <LatestReading deviceId={deviceId} />
      <h2>Power</h2>
      <PowerHistory deviceId={deviceId} />
    </>
  );
}

function PowerHistory({ deviceId }: { deviceId: string }) {
  const [range, setRange] = useState<RangeKey>('24h');
  const series = usePowerSeries(deviceId, range);

  return (
    <>
      <fieldset className="ranges">
        <legend className="visually-hidden">Time range</legend>
        {(Object.keys(ranges) as RangeKey[]).map((key) => (
          <label key={key}>
            <input type="radio" name="range" checked={range === key} onChange={() => setRange(key)} /> {ranges[key].label}
          </label>
        ))}
      </fieldset>
      {series.isPending && <p role="status">Loading power…</p>}
      {series.isError && (
        <>
          <Notice kind="error">{series.data ? 'The chart could not be refreshed and may be out of date.' : 'Power could not be loaded.'}</Notice>
          <button type="button" onClick={() => series.refetch()}>
            Try again
          </button>
        </>
      )}
      {series.data?.points.length === 0 && <p>No power was measured in the last {ranges[range].label}.</p>}
      {series.data && series.data.points.length > 0 && <PowerChart key={range} series={series.data} range={range} />}
    </>
  );
}
