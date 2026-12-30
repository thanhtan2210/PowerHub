import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { segments, ticks, timeTicks } from './chart';

const id = '0199aaaa-0000-7000-8000-000000000001';
const hour = 3_600_000;
const start = Math.floor(Date.now() / hour) * hour - 10 * hour;
const at = (hours: number) => new Date(start + hours * hour).toISOString();
const point = (hours: number, average: number) => ({ at: at(hours), average, minimum: average - 5, maximum: average + 5, count: 6 });

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const latest = (isStale: boolean) => ({
  observedAt: at(9),
  ingestedAt: at(9),
  isStale,
  measurements: [{ name: 'powerW', unit: 'W', value: 240 }],
});
const series = (points: unknown[]) => ({ measurement: 'powerW', unit: 'W', interval: '1h', from: at(0), to: at(10), points });

let answers: { latest: () => Response; readings: (request: Request) => Response | Promise<Response> };

async function renderPage() {
  const { DevicePage } = await import('./DevicePage');
  return render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <MemoryRouter initialEntries={[`/devices/${id}`]}>
        <Routes>
          <Route path="/devices/:deviceId" element={<DevicePage />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  vi.resetModules();
  answers = { latest: () => json(200, latest(false)), readings: () => json(200, series([point(0, 100), point(1, 200)])) };
  vi.stubGlobal('fetch', async (request: Request) => {
    if (request.url.endsWith('/latest')) {
      return answers.latest();
    }
    return request.url.includes('/readings?') ? answers.readings(request) : json(200, { id, name: 'Kitchen meter' });
  });
});

describe('DevicePage', () => {
  it('shows the latest value with its time and no stale mark while it is current', async () => {
    await renderPage();

    expect(await screen.findByText('240 W')).toBeInTheDocument();
    expect(screen.getByText(/measured/i).querySelector('time')).toHaveAttribute('datetime', at(9));
    expect(screen.queryByText('Stale')).not.toBeInTheDocument();
  });

  it('marks an old value as stale', async () => {
    answers.latest = () => json(200, latest(true));
    await renderPage();

    expect(await screen.findByText('Stale')).toBeInTheDocument();
  });

  it('treats a device Telemetry does not know yet as having no measurements', async () => {
    answers.latest = () => json(404, { status: 404 });
    await renderPage();

    expect(await screen.findByText('No measurements yet.')).toBeInTheDocument();
  });

  it('names unit, interval and time zone, and lists the values in a table', async () => {
    await renderPage();

    expect(await screen.findByText(/average power in W, per hour\. times in /i)).toBeInTheDocument();
    const rows = within(screen.getByRole('table', { hidden: true })).getAllByRole('row', { hidden: true });
    expect(rows).toHaveLength(3);
  });

  it('says so when nothing was measured in the range', async () => {
    answers.readings = () => json(200, series([]));
    await renderPage();

    expect(await screen.findByText('No power was measured in the last 24 hours.')).toBeInTheDocument();
  });

  it('reads out values with the arrow keys', async () => {
    await renderPage();
    (await screen.findByRole('img', { name: /average power/i })).focus();
    await userEvent.keyboard('{ArrowRight}{ArrowRight}');

    expect(screen.getByText('200 W')).toBeInTheDocument();
  });

  it('offers a retry after a failure', async () => {
    answers.readings = () => json(500, {});
    await renderPage();
    const retry = await screen.findByRole('button', { name: 'Try again' });

    answers.readings = () => json(200, series([point(0, 100), point(1, 200)]));
    await userEvent.click(retry);

    expect(await screen.findByRole('img', { name: /average power/i })).toBeInTheDocument();
  });

  it('cancels the running request when another range is chosen', async () => {
    const requests: Request[] = [];
    answers.readings = (request) => {
      requests.push(request);
      return requests.length === 1 ? new Promise<Response>(() => {}) : json(200, series([point(0, 100), point(1, 200)]));
    };
    await renderPage();
    await userEvent.click(await screen.findByRole('radio', { name: '30 days' }));

    expect(await screen.findByText(/per day\. times in UTC/i)).toBeInTheDocument();
    expect(requests[0]!.signal.aborted).toBe(true);
    expect(requests[1]!.url).toContain('interval=1d');
  });
});

describe('chart', () => {
  it('breaks the line where an interval is missing', () => {
    const parts = segments([point(0, 1), point(1, 2), point(4, 3)], hour);

    expect(parts.map((part) => part.length)).toEqual([2, 1]);
  });

  it('labels evenly spaced times', () => {
    const day = 24 * hour;
    for (const [range, span, gap] of [['24h', day, 4 * hour], ['30d', 30 * day, 5 * day]] as const) {
      const times = timeTicks(start, start + span, range).map((time) => Date.parse(time));

      expect(times).toHaveLength(6);
      expect(new Set(times.slice(1).map((time, index) => time - times[index]!))).toEqual(new Set([gap]));
    }
  });

  it('uses round ticks that cover the maximum', () => {
    expect(ticks(870)).toEqual([0, 250, 500, 750, 1000]);
    expect(ticks(0)).toEqual([0, 1]);
  });
});
