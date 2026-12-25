import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { clearDemoAutoStartSuppression } from '../auth/signInLocation';
import { FormPanel } from '../forms/FormPanel';
import { notSignedIn, stubApi } from '../testing/fakeApi';
import { renderApp } from '../testing/renderApp';

const demoUser = {
  name: 'Demo Planner',
  email: 'demo@local',
  role: 'Planner' as const,
  canPlan: true,
  canAdminister: false,
};

const activeDemoStatus = {
  enabled: true,
  active: true,
  idleTimeoutMinutes: 20,
  maxSessions: 50,
  expiresAt: '2026-11-16T07:20:00Z',
  clock: {
    virtualNow: '2026-11-16T07:00:00Z',
    speed: 'RealTime' as const,
    speedMultiplier: 1,
    interactionPaused: false,
    eventPaused: false,
    isRunning: true,
    serverTime: '2026-11-16T07:00:00Z',
  },
  demoEvents: {
    autoPilot: false,
    events: [],
    pendingRushOrder: null,
    pendingConflict: null,
  },
};

describe('Demo auth flow and FormPanel submit guard', () => {
  afterEach(() => {
    clearDemoAutoStartSuppression();
  });

  it('clicking Planner Sign In after a reload stays on /sign-in without auto-restarting a demo sandbox', async () => {
    const user = userEvent.setup();
    let demoActive = true;
    const startSessionCalls = vi.fn();

    stubApi({
      'GET /api/v1/demo/status': () => ({
        status: 200,
        body: demoActive
          ? activeDemoStatus
          : { enabled: true, active: false, idleTimeoutMinutes: 20, maxSessions: 50, expiresAt: null, clock: null },
      }),
      'GET /api/v1/me': () => (demoActive ? { status: 200, body: demoUser } : notSignedIn()),
      'GET /api/v1/calendars': () => ({
        status: 200,
        body: [{ id: 1, name: 'Plant', isPlantDefault: true, timeZone: 'Europe/Berlin', shifts: [] }],
      }),
      'GET /api/v1/versions/live/dashboard': () => ({
        status: 200,
        body: {
          overdueOrders: [],
          dueSoonOrders: [],
          unscheduledLotCount: 0,
          conflictedPlacementCount: 0,
          downMachines: [],
        },
      }),
      'POST /api/v1/demo/exit': () => {
        demoActive = false;
        return { status: 204 };
      },
      'POST /api/v1/demo/session': () => {
        startSessionCalls();
        demoActive = true;
        return { status: 200, body: activeDemoStatus };
      },
    });

    renderApp('/dashboard');

    const signInSwitch = await screen.findByRole('button', { name: 'Planner Sign In' });
    await user.click(signInSwitch);

    await waitFor(() => {
      expect(screen.getByRole('heading', { name: 'Sign in' })).toBeInTheDocument();
    });
    expect(startSessionCalls).not.toHaveBeenCalled();
  });

  it('FormPanel ignores rapid double-submit before pending state propagates', () => {
    const onSubmit = vi.fn();
    render(
      <FormPanel
        accessibleName="Test form"
        problem={null}
        pending={false}
        submitLabel="Save"
        onSubmit={onSubmit}
      >
        <p>Body</p>
      </FormPanel>,
    );

    const button = screen.getByRole('button', { name: 'Save' });
    // Synchronous double-click within the same tick before React re-renders pending=true.
    button.click();
    button.click();

    expect(onSubmit).toHaveBeenCalledTimes(1);
  });
});
