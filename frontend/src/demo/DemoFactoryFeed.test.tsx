import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import type { DemoClockResponse, DemoEventsResponse, DemoFactoryEventResponse, DemoStatusResponse } from '../api/generated';
import { plannerUser, stubApi } from '../testing/fakeApi';
import { renderApp } from '../testing/renderApp';

const baseClock: DemoClockResponse = {
  virtualNow: '2026-12-28T08:00:00Z',
  speed: 'Fast',
  speedMultiplier: 300,
  interactionPaused: false,
  eventPaused: false,
  isRunning: true,
  serverTime: '2026-12-28T08:00:00Z',
};

function makeStatus(overrides: Partial<DemoEventsResponse> = {}, clockOverrides: Partial<DemoClockResponse> = {}): DemoStatusResponse {
  return {
    enabled: true,
    active: true,
    idleTimeoutMinutes: 20,
    maxSessions: 50,
    expiresAt: '2026-12-28T08:20:00Z',
    clock: { ...baseClock, ...clockOverrides },
    demoEvents: {
      autoPilot: false,
      events: [],
      pendingRushOrder: null,
      pendingConflict: null,
      ...overrides,
    },
  };
}

function stubDemoSchedule(status: DemoStatusResponse, extraRoutes: Parameters<typeof stubApi>[0] = {}) {
  return stubApi({
    'GET /api/v1/demo/status': () => ({ status: 200, body: status }),
    'GET /api/v1/me': () => ({ status: 200, body: { ...plannerUser, name: 'Demo Planner', email: 'demo@local' } }),
    'GET /api/v1/versions': () => ({
      status: 200,
      body: [{ id: 1, name: 'Live', isLive: true, actions: { canRename: false, canDelete: false, canPublish: false } }],
    }),
    'GET /api/v1/versions/live/timeline': () => ({
      status: 200,
      body: { start: '2026-12-28T00:00:00Z', end: '2027-01-11T00:00:00Z', resourceTypes: [] },
    }),
    'GET /api/v1/versions/live/unscheduled-lots': () => ({ status: 200, body: [] }),
    'GET /api/v1/versions/live/conflicts': () => ({ status: 200, body: [] }),
    ...extraRoutes,
  });
}

describe('DemoFactoryFeed (black-box)', () => {
  it('renders live factory events with order links and toggles collapse', async () => {
    const user = userEvent.setup();
    const rushEvent: DemoFactoryEventResponse = {
      id: 1,
      type: 'RushOrderInjected',
      timestamp: '2026-12-28T08:00:00Z',
      title: 'Urgent rush order RUSH-001',
      message: 'Apex Motors requested 120× TIRE-A due 2026-12-29.',
      orderId: 9,
      orderNo: 'RUSH-001',
      resourceId: null,
      resourceName: null,
      lotId: 44,
      conflictCount: 0,
    };
    stubDemoSchedule(makeStatus({ events: [rushEvent] }));

    renderApp('/schedule');

    expect(await screen.findByText('Urgent rush order RUSH-001')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'View RUSH-001' })).toHaveAttribute('href', '/orders/9');

    const toggle = screen.getByRole('button', { name: /Live Factory Feed/i });
    await user.click(toggle);
    expect(toggle).toHaveAttribute('aria-expanded', 'false');
    expect(screen.queryByText('Urgent rush order RUSH-001')).not.toBeInTheDocument();
  });

  it('triggers auto-reschedule and fix-manually endpoints from the interactive conflict prompt', async () => {
    const user = userEvent.setup();
    let currentStatus = makeStatus(
      {
        pendingConflict: {
          unavailabilityId: 10,
          resourceId: 5,
          resourceName: 'Curing Press 1',
          reason: 'Hydraulic pressure drop',
          lotIds: [11, 12],
          autoPilotResolving: false,
        },
      },
      { eventPaused: true, isRunning: false, speedMultiplier: 0 },
    );
    const requests = stubDemoSchedule(currentStatus, {
      'GET /api/v1/demo/status': () => ({ status: 200, body: currentStatus }),
      'POST /api/v1/demo/conflicts/auto-reschedule': () => {
        currentStatus = makeStatus({ pendingConflict: null });
        return { status: 200, body: currentStatus };
      },
      'POST /api/v1/demo/conflicts/fix-manually': () => {
        currentStatus = makeStatus({ pendingConflict: null });
        return { status: 200, body: currentStatus };
      },
    });

    renderApp('/schedule');

    expect(await screen.findByText(/Curing Press 1 down/i)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Auto-reschedule' }));
    await waitFor(() => {
      expect(requests.some((r) => r.method === 'POST' && r.path === '/api/v1/demo/conflicts/auto-reschedule')).toBe(true);
    });
  });

  it('triggers fix-manually endpoint when planner chooses Fix it myself', async () => {
    const user = userEvent.setup();
    let currentStatus = makeStatus(
      {
        pendingConflict: {
          unavailabilityId: 11,
          resourceId: 5,
          resourceName: 'Curing Press 2',
          reason: 'Heater fault',
          lotIds: [21],
          autoPilotResolving: false,
        },
      },
      { eventPaused: true, isRunning: false, speedMultiplier: 0 },
    );
    const requests = stubDemoSchedule(currentStatus, {
      'GET /api/v1/demo/status': () => ({ status: 200, body: currentStatus }),
      'POST /api/v1/demo/conflicts/fix-manually': () => {
        currentStatus = makeStatus({ pendingConflict: null });
        return { status: 200, body: currentStatus };
      },
    });

    renderApp('/schedule');

    expect(await screen.findByText(/Curing Press 2 down/i)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Fix it myself' }));
    await waitFor(() => {
      expect(requests.some((r) => r.method === 'POST' && r.path === '/api/v1/demo/conflicts/fix-manually')).toBe(true);
    });
  });
});
