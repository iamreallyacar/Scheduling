import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { notSignedIn, plannerUser, stubApi } from '../testing/fakeApi';
import { renderApp } from '../testing/renderApp';

describe('Demo sandbox entry and DemoBar', () => {
  it('auto-starts a demo sandbox when demo mode is enabled and the visitor is unauthenticated', async () => {
    let demoActive = false;
    const requests = stubApi({
      'GET /api/v1/demo/status': () => ({
        status: 200,
        body: { enabled: true, active: demoActive, idleTimeoutMinutes: 20, maxSessions: 50, expiresAt: demoActive ? '2026-12-25T13:00:00Z' : null },
      }),
      'POST /api/v1/demo/session': () => {
        demoActive = true;
        return {
          status: 200,
          body: { enabled: true, active: true, idleTimeoutMinutes: 20, maxSessions: 50, expiresAt: '2026-12-25T13:00:00Z' },
        };
      },
      'GET /api/v1/me': () => (demoActive ? { status: 200, body: { ...plannerUser, name: 'Demo Planner', email: 'demo@local' } } : notSignedIn()),
      'GET /api/v1/versions/live/dashboard': () => ({
        status: 200,
        body: { dueSoonUntil: '2027-01-01', overdueOrders: [], dueSoonOrders: [], unscheduledLotCount: 0, conflictedPlacementCount: 0, downMachines: [] },
      }),
    });

    renderApp('/dashboard');

    expect(await screen.findByText(/Demo Sandbox/i)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Reset Demo' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Planner Sign In' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Sign out' })).not.toBeInTheDocument();
    expect(requests.some((r) => r.method === 'POST' && r.path === '/api/v1/demo/session')).toBe(true);
  });

  it('resets the demo sandbox and switches to Planner Sign In cleanly', async () => {
    const user = userEvent.setup();
    let demoActive = true;
    const requests = stubApi({
      'GET /api/v1/demo/status': () => ({
        status: 200,
        body: { enabled: true, active: demoActive, idleTimeoutMinutes: 20, maxSessions: 50, expiresAt: demoActive ? '2026-12-25T13:00:00Z' : null },
      }),
      'POST /api/v1/demo/reset': () => ({
        status: 200,
        body: { enabled: true, active: true, idleTimeoutMinutes: 20, maxSessions: 50, expiresAt: '2026-12-25T13:20:00Z' },
      }),
      'POST /api/v1/demo/exit': () => {
        demoActive = false;
        return { status: 204 };
      },
      'GET /api/v1/me': () => (demoActive ? { status: 200, body: { ...plannerUser, name: 'Demo Planner', email: 'demo@local' } } : notSignedIn()),
      'GET /api/v1/versions/live/dashboard': () => ({
        status: 200,
        body: { dueSoonUntil: '2027-01-01', overdueOrders: [], dueSoonOrders: [], unscheduledLotCount: 0, conflictedPlacementCount: 0, downMachines: [] },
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
