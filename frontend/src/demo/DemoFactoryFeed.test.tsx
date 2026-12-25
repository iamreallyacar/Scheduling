import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { MemoryRouter } from 'react-router';
import { describe, expect, it, vi } from 'vitest';
import { DemoFactoryFeed } from './DemoFactoryFeed';
import { DemoClockContext, type DemoClockContextValue } from './demoClockContext';

function renderFeed(children: ReactNode) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter>{children}</MemoryRouter>
    </QueryClientProvider>,
  );
}

function makeContext(overrides: Partial<DemoClockContextValue> = {}): DemoClockContextValue {
  return {
    isDemoActive: true,
    clock: {
      virtualNow: '2026-12-28T08:00:00Z',
      speed: 'Fast',
      speedMultiplier: 300,
      interactionPaused: false,
      eventPaused: false,
      isRunning: true,
      serverTime: '2026-12-28T08:00:00Z',
    },
    virtualNowMs: Date.parse('2026-12-28T08:00:00Z'),
    interactionPaused: false,
    eventPaused: false,
    autoPilot: false,
    events: [],
    pendingRushOrder: null,
    pendingConflict: null,
    focusedLotId: null,
    requestFocusLot: vi.fn(),
    clearFocusLot: vi.fn(),
    setSpeed: vi.fn(),
    setAutoPilot: vi.fn(),
    autoReschedule: vi.fn(),
    fixManually: vi.fn(),
    isUpdatingSpeed: false,
    isResolvingConflict: false,
    clockError: null,
    acquireInteractionPause: vi.fn(),
    releaseInteractionPause: vi.fn(),
    ...overrides,
  };
}

describe('DemoFactoryFeed', () => {
  it('renders events with links and toggles collapse', async () => {
    const user = userEvent.setup();
    const requestFocusLot = vi.fn();
    const ctx = makeContext({
      requestFocusLot,
      events: [
        {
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
        },
      ],
    });

    renderFeed(
      <DemoClockContext value={ctx}>
        <DemoFactoryFeed />
      </DemoClockContext>,
    );

    expect(screen.getByText('Urgent rush order RUSH-001')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'View RUSH-001' })).toHaveAttribute('href', '/orders/9');

    await user.click(screen.getByRole('button', { name: 'Focus lot' }));
    expect(requestFocusLot).toHaveBeenCalledWith(44);

    const toggle = screen.getByRole('button', { name: /Live Factory Feed/i });
    await user.click(toggle);
    expect(toggle).toHaveAttribute('aria-expanded', 'false');
    expect(screen.queryByText('Urgent rush order RUSH-001')).not.toBeInTheDocument();
  });

  it('shows Interactive conflict prompt with Fix it myself and Auto-reschedule buttons', async () => {
    const user = userEvent.setup();
    const autoReschedule = vi.fn();
    const fixManually = vi.fn();
    const requestFocusLot = vi.fn();
    const ctx = makeContext({
      autoReschedule,
      fixManually,
      requestFocusLot,
      pendingConflict: {
        unavailabilityId: 12,
        resourceId: 3,
        resourceName: 'Curing Press 1',
        reason: 'Hydraulic seal leak',
        lotIds: [71, 72],
        autoPilotResolving: false,
      },
    });

    renderFeed(
      <DemoClockContext value={ctx}>
        <DemoFactoryFeed />
      </DemoClockContext>,
    );

    expect(screen.getByRole('alert')).toHaveTextContent('Curing Press 1 down');
    expect(screen.getByRole('alert')).toHaveTextContent('2 unstarted lots conflicted');

    await user.click(screen.getByRole('button', { name: 'Auto-reschedule' }));
    expect(autoReschedule).toHaveBeenCalledTimes(1);

    await user.click(screen.getByRole('button', { name: 'Fix it myself' }));
    expect(fixManually).toHaveBeenCalledTimes(1);
    expect(requestFocusLot).toHaveBeenCalledWith(71);
  });
});
