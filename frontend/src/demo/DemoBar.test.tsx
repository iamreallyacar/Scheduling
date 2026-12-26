import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { notSignedIn, plannerUser, stubApi } from '../testing/fakeApi';
import { renderApp } from '../testing/renderApp';
import type { DemoClockResponse, DemoClockSpeed, UpdateDemoClockRequest } from '../api/generated';

function makeClock(overrides: Partial<DemoClockResponse> = {}): DemoClockResponse {
  const speed: DemoClockSpeed = overrides.speed ?? 'RealTime';
  const interactionPaused = overrides.interactionPaused ?? false;
  const isRunning = !interactionPaused && speed !== 'Paused';
  const multiplier = !isRunning ? 0 : speed === 'TimeLapse' ? 3600 : speed === 'Fast' ? 300 : 1;
  return {
    virtualNow: overrides.virtualNow ?? '2026-12-28T08:00:00Z',
    speed,
    speedMultiplier: overrides.speedMultiplier ?? multiplier,
    interactionPaused,
    isRunning: overrides.isRunning ?? isRunning,
    serverTime: overrides.serverTime ?? '2026-12-28T08:00:00Z',
  };
}

describe('Demo sandbox entry, DemoBar, and virtual factory clock', () => {
  it('auto-starts a demo sandbox when demo mode is enabled and renders virtual clock controls', async () => {
    let demoActive = false;
    const clock = makeClock({ speed: 'RealTime' });
    const requests = stubApi({
      'GET /api/v1/demo/status': () => ({
        status: 200,
        body: {
          enabled: true,
          active: demoActive,
          idleTimeoutMinutes: 20,
          maxSessions: 50,
          expiresAt: demoActive ? '2026-12-28T08:20:00Z' : null,
          clock: demoActive ? clock : null,
        },
      }),
      'POST /api/v1/demo/session': () => {
        demoActive = true;
        return {
          status: 200,
          body: { enabled: true, active: true, idleTimeoutMinutes: 20, maxSessions: 50, expiresAt: '2026-12-28T08:20:00Z', clock },
        };
      },
      'GET /api/v1/me': () => (demoActive ? { status: 200, body: { ...plannerUser, name: 'Demo Planner', email: 'demo@local' } } : notSignedIn()),
      'GET /api/v1/versions/live/dashboard': () => ({
        status: 200,
        body: { dueSoonUntil: '2027-01-04', overdueOrders: [], dueSoonOrders: [], unscheduledLotCount: 0, conflictedPlacementCount: 0, downMachines: [] },
      }),
    });

    renderApp('/dashboard');

    expect(await screen.findByText(/Demo Sandbox/i)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Pause' })).toHaveAttribute('aria-pressed', 'false');
    expect(screen.getByRole('button', { name: '1×' })).toHaveAttribute('aria-pressed', 'true');
    expect(screen.getByRole('button', { name: 'Fast' })).toHaveAttribute('aria-pressed', 'false');
    expect(screen.getByRole('button', { name: 'Time-lapse' })).toHaveAttribute('aria-pressed', 'false');
    expect(screen.getByTestId('demo-clock-time')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Reset Demo' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Planner Sign In' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Sign out' })).not.toBeInTheDocument();
    expect(requests.some((r) => r.method === 'POST' && r.path === '/api/v1/demo/session')).toBe(true);
  });

  it('switches virtual clock speeds via PUT /api/v1/demo/clock and refreshes operational data', async () => {
    const user = userEvent.setup();
    let currentClock = makeClock({ speed: 'Paused' });
    let dashboardCalls = 0;

    const requests = stubApi({
      'GET /api/v1/demo/status': () => ({
        status: 200,
        body: { enabled: true, active: true, idleTimeoutMinutes: 20, maxSessions: 50, expiresAt: '2026-12-28T08:20:00Z', clock: currentClock },
      }),
      'PUT /api/v1/demo/clock': (req) => {
        const body = req.body as UpdateDemoClockRequest;
        currentClock = makeClock({
          virtualNow: '2026-12-28T09:15:00Z',
          speed: body.speed ?? currentClock.speed,
          interactionPaused: body.interactionPaused ?? currentClock.interactionPaused,
        });
        return {
          status: 200,
          body: { enabled: true, active: true, idleTimeoutMinutes: 20, maxSessions: 50, expiresAt: '2026-12-28T08:20:00Z', clock: currentClock },
        };
      },
      'GET /api/v1/me': () => ({ status: 200, body: { ...plannerUser, name: 'Demo Planner', email: 'demo@local' } }),
      'GET /api/v1/versions/live/dashboard': () => {
        dashboardCalls += 1;
        return {
          status: 200,
          body: { dueSoonUntil: '2027-01-04', overdueOrders: [], dueSoonOrders: [], unscheduledLotCount: 0, conflictedPlacementCount: 0, downMachines: [] },
        };
      },
    });

    renderApp('/dashboard');
    expect(await screen.findByRole('button', { name: 'Pause' })).toHaveAttribute('aria-pressed', 'true');
    const callsBefore = dashboardCalls;

    await user.click(screen.getByRole('button', { name: 'Fast' }));
    await waitFor(() => {
      expect(screen.getByRole('button', { name: 'Fast' })).toHaveAttribute('aria-pressed', 'true');
    });
    expect(requests.some((r) => r.method === 'PUT' && r.path === '/api/v1/demo/clock')).toBe(true);
    await waitFor(() => {
      expect(dashboardCalls).toBeGreaterThan(callsBefore);
    });
  });

  it('auto-pauses the virtual clock while the placement drawer is open and resumes on close', async () => {
    const user = userEvent.setup();
    let currentClock = makeClock({ speed: 'Fast', virtualNow: '2026-12-28T08:00:00Z' });
    const clockUpdates: UpdateDemoClockRequest[] = [];

    stubApi({
      'GET /api/v1/demo/status': () => ({
        status: 200,
        body: { enabled: true, active: true, idleTimeoutMinutes: 20, maxSessions: 50, expiresAt: '2026-12-28T08:20:00Z', clock: currentClock },
      }),
      'PUT /api/v1/demo/clock': (req) => {
        const body = req.body as UpdateDemoClockRequest;
        clockUpdates.push(body);
        currentClock = makeClock({
          virtualNow: currentClock.virtualNow,
          speed: body.speed ?? currentClock.speed,
          interactionPaused: body.interactionPaused ?? currentClock.interactionPaused,
        });
        return {
          status: 200,
          body: { enabled: true, active: true, idleTimeoutMinutes: 20, maxSessions: 50, expiresAt: '2026-12-28T08:20:00Z', clock: currentClock },
        };
      },
      'GET /api/v1/me': () => ({ status: 200, body: { ...plannerUser, name: 'Demo Planner', email: 'demo@local' } }),
      'GET /api/v1/versions': () => ({
        status: 200,
        body: [{ id: 1, name: 'Live', isLive: true, actions: { canRename: false, canDelete: false, canDiff: false, canPublish: false } }],
      }),
      'GET /api/v1/versions/live/timeline': () => ({
        status: 200,
        body: {
          start: '2026-12-28T00:00:00Z',
          end: '2027-01-11T00:00:00Z',
          resourceTypes: [
            {
              id: 1,
              name: 'Extrusion line',
              resources: [
                {
                  id: 1,
                  name: 'Extruder 1',
                  isActive: true,
                  status: 'Idle',
                  workingPeriods: [{ start: '2026-12-28T00:00:00Z', end: '2027-01-11T00:00:00Z' }],
                  unavailabilities: [],
                  placements: [],
                },
              ],
            },
          ],
        },
      }),
      'GET /api/v1/versions/live/conflicts': () => ({ status: 200, body: [] }),
      'GET /api/v1/versions/live/unscheduled-lots': () => ({
        status: 200,
        body: [
          {
            id: 50,
            lotNo: 1,
            quantity: 50,
            durationMinutes: 120,
            orderId: 5,
            orderNo: 'DEMO-1005',
            dueDate: '2027-01-02',
            sequenceNo: 1,
            resourceType: { id: 1, name: 'Extrusion line' },
            predecessors: [],
          },
        ],
      }),
      'GET /api/v1/resources': () => ({
        status: 200,
        body: [
          {
            id: 1,
            name: 'Extruder 1',
            resourceType: { id: 1, name: 'Extrusion line' },
            calendar: { id: 1, name: 'Plant Default' },
            isActive: true,
            status: 'Idle',
          },
        ],
      }),
    });

    renderApp('/schedule');
    const placeButton = await screen.findByRole('button', { name: 'Place...' });
    await user.click(placeButton);

    await waitFor(() => {
      expect(clockUpdates.some((u) => u.interactionPaused === true)).toBe(true);
    });
    expect(await screen.findByText(/Paused while editing/i)).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Cancel' }));
    await waitFor(() => {
      expect(clockUpdates.some((u) => u.interactionPaused === false)).toBe(true);
    });
  });

  it('resets the demo sandbox and switches to Planner Sign In cleanly', async () => {
    const user = userEvent.setup();
    let demoActive = true;
    const clock = makeClock({ speed: 'Paused' });
    const requests = stubApi({
      'GET /api/v1/demo/status': () => ({
        status: 200,
        body: {
          enabled: true,
          active: demoActive,
          idleTimeoutMinutes: 20,
          maxSessions: 50,
          expiresAt: demoActive ? '2026-12-28T08:20:00Z' : null,
          clock: demoActive ? clock : null,
        },
      }),
      'POST /api/v1/demo/reset': () => ({
        status: 200,
        body: { enabled: true, active: true, idleTimeoutMinutes: 20, maxSessions: 50, expiresAt: '2026-12-28T08:40:00Z', clock },
      }),
      'POST /api/v1/demo/exit': () => {
        demoActive = false;
        return { status: 204 };
      },
      'GET /api/v1/me': () => (demoActive ? { status: 200, body: { ...plannerUser, name: 'Demo Planner', email: 'demo@local' } } : notSignedIn()),
      'GET /api/v1/versions/live/dashboard': () => ({
        status: 200,
        body: { dueSoonUntil: '2027-01-04', overdueOrders: [], dueSoonOrders: [], unscheduledLotCount: 0, conflictedPlacementCount: 0, downMachines: [] },
      }),
    });

    renderApp('/dashboard');
    await user.click(await screen.findByRole('button', { name: 'Reset Demo' }));
    await waitFor(() => {
      expect(requests.some((r) => r.method === 'POST' && r.path === '/api/v1/demo/reset')).toBe(true);
    });

    await user.click(screen.getByRole('button', { name: 'Planner Sign In' }));
    expect(await screen.findByRole('heading', { name: 'Sign in' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Try Interactive Demo' })).toBeInTheDocument();
    expect(requests.some((r) => r.method === 'POST' && r.path === '/api/v1/demo/exit')).toBe(true);
  });
});
