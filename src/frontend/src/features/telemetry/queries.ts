import { useQuery } from '@tanstack/react-query';
import { api, ApiError, unwrap } from '../../api/client';
import type { components } from '../../api/telemetry';

export type SeriesPoint = components['schemas']['SeriesPoint'];
export type Series = components['schemas']['SeriesResponse'];

const refreshMs = 30_000;
const hour = 3_600_000;

export const ranges = {
  '24h': { label: '24 hours', spanMs: 24 * hour, interval: '1h', widthMs: hour },
  '7d': { label: '7 days', spanMs: 7 * 24 * hour, interval: '1h', widthMs: hour },
  '30d': { label: '30 days', spanMs: 30 * 24 * hour, interval: '1d', widthMs: 24 * hour },
} as const;

export type RangeKey = keyof typeof ranges;

/**
 * The newest measurements of a device. Null while Telemetry does not know the device yet:
 * it learns about a registration from an event, a moment later.
 */
export function useLatest(deviceId: string) {
  return useQuery({
    queryKey: ['telemetry', deviceId, 'latest'],
    queryFn: async ({ signal }) => {
      try {
        return await unwrap(api.GET('/api/v1/telemetry/devices/{deviceId}/latest', { params: { path: { deviceId } }, signal }));
      } catch (error) {
        if (error instanceof ApiError && error.status === 404) {
          return null;
        }
        throw error;
      }
    },
    refetchInterval: refreshMs,
  });
}

/** Selecting another range aborts the request of the previous one through the signal (FE-TEL-004). */
export function usePowerSeries(deviceId: string, range: RangeKey) {
  const { spanMs, interval, widthMs } = ranges[range];
  return useQuery({
    queryKey: ['telemetry', deviceId, 'power', range],
    queryFn: ({ signal }) => {
      const now = Date.now();
      // Starts on an interval boundary, so the first point is not a partial interval.
      const from = new Date(Math.ceil((now - spanMs) / widthMs) * widthMs).toISOString();
      return unwrap(
        api.GET('/api/v1/telemetry/devices/{deviceId}/readings', {
          params: { path: { deviceId }, query: { measurement: 'powerW', interval, from, to: new Date(now).toISOString() } },
          signal,
        }),
      );
    },
    refetchInterval: refreshMs,
  });
}
