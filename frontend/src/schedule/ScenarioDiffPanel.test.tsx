import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ScenarioDiffResponse, ScheduleVersionResponse } from '../api/generated';
import { plannerUser, stubApi, viewerUser } from '../testing/fakeApi';
import { plantCalendar } from '../testing/plantCalendar';
import { renderApp } from '../testing/renderApp';

const liveVersion: ScheduleVersionResponse = {
  id: 1,
  name: 'Live',
  isLive: true,
  actions: { canRename: false, canDelete: false },
};

const overtimeScenario: ScheduleVersionResponse = {
  id: 2,
  name: 'Overtime Plan',
  isLive: false,
  actions: { canRename: true, canDelete: true },
};

const emptyTimeline = {
  start: '2026-11-16T00:00:00Z',
  end: '2026-11-30T00:00:00Z',
  resourceTypes: [],
};

const cleanDiff: ScenarioDiffResponse = {
  versionId: 2,
  versionName: 'Overtime Plan',
  liveFingerprint: 'fp-v1',
  kpis: {
    liveScheduledLots: 1,
    scenarioScheduledLots: 2,
    scheduledLotsDelta: 1,
    liveUnscheduledLots: 2,
    scenarioUnscheduledLots: 1,
    unscheduledLotsDelta: -1,
    liveLateOrders: 1,
    scenarioLateOrders: 0,
    lateOrdersDelta: -1,
    liveConflicts: 0,
    scenarioConflicts: 0,
    conflictsDelta: 0,
  },
  deltas: [
    {
      kind: 'Added',
      lotId: 101,
      lotNo: 1,
      orderId: 10,
      orderNo: 'SO-100',
      sequenceNo: 2,
      resourceType: { id: 2, name: 'Curing' },
      livePlacement: null,
      scenarioPlacement: {
        resource: { id: 5, name: 'Press 1' },
        plannedStart: '2026-11-16T13:00:00Z',
        plannedEnd: '2026-11-16T15:00:00Z',
      },
    },
  ],
  blockers: [],
  canPublish: true,
};

const blockedDiff: ScenarioDiffResponse = {
  ...cleanDiff,
  canPublish: false,
  blockers: [
    {
      kind: 'Conflict',
      lotId: 101,
      lotNo: 1,
      orderId: 10,
      orderNo: 'SO-100',
      sequenceNo: 2,
      resource: { id: 5, name: 'Press 1' },
      rule: 'R1',
      code: 'rule.inactive',
      detail: 'This machine is inactive.',
    },
  ],
};

const ok = <T,>(body: T) => () => ({ status: 200, body });

describe('scenario diff and publish panel', () => {
  it('shows KPI deltas, handles 409 stale refresh, and publishes back to Live', async () => {
    const user = userEvent.setup();
    let currentDiff = cleanDiff;
    let publishCalls = 0;

    stubApi({
      'GET /api/v1/me': ok(plannerUser),
      'GET /api/v1/calendars': ok([plantCalendar]),
      'GET /api/v1/versions': ok([liveVersion, overtimeScenario]),
      'GET /api/v1/versions/live/timeline': ok(emptyTimeline),
      'GET /api/v1/versions/live/conflicts': ok([]),
      'GET /api/v1/versions/live/unscheduled-lots': ok([]),
      'GET /api/v1/versions/2/timeline': ok(emptyTimeline),
      'GET /api/v1/versions/2/conflicts': ok([]),
      'GET /api/v1/versions/2/unscheduled-lots': ok([]),
      'GET /api/v1/versions/2/diff': () => ({ status: 200, body: currentDiff }),
      'POST /api/v1/versions/2/publish': (req) => {
        publishCalls++;
        const body = req.body as { liveFingerprint: string; deleteScenarioAfterPublish: boolean };
        if (body.liveFingerprint === 'fp-v1') {
          currentDiff = { ...cleanDiff, liveFingerprint: 'fp-v2' };
          return {
            status: 409,
            body: {
              title: 'Conflict',
              status: 409,
              code: 'version.publish_stale',
              detail: 'The live schedule changed since this diff was reviewed. Refresh the diff and review again before publishing.',
            },
          };
        }
        return {
          status: 200,
          body: {
            publishedVersionId: 2,
            publishedVersionName: 'Overtime Plan',
            scenarioDeleted: body.deleteScenarioAfterPublish,
            addedCount: 1,
            removedCount: 0,
            movedCount: 0,
            newLiveFingerprint: 'fp-v3',
          },
        };
      },
    });

    renderApp('/schedule?version=2');

    await user.click(await screen.findByRole('button', { name: 'Review diff & publish' }));
    expect(await screen.findByText('Scenario diff vs. Live')).toBeInTheDocument();
    expect(screen.getByText('1 → 2 (+1)')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'SO-100 · Stage 2 · Lot 1' })).toBeInTheDocument();

    // First publish hits 409 stale -> shows refresh prompt and disables publish.
    await user.click(screen.getByRole('button', { name: 'Publish to Live' }));
    expect(await screen.findByText(/The live schedule changed since this diff was reviewed/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Publish to Live' })).toBeDisabled();

    // Refresh diff -> fetches fp-v2 and re-enables publish.
    const refreshButtons = screen.getAllByRole('button', { name: 'Refresh diff' });
    const lastRefresh = refreshButtons[refreshButtons.length - 1];
    expect(lastRefresh).toBeDefined();
    if (lastRefresh !== undefined) {
      await user.click(lastRefresh);
    }
    await waitFor(() => {
      expect(screen.getByRole('button', { name: 'Publish to Live' })).toBeEnabled();
    });

    // Publish succeeds and switches back to Live (sandbox banner disappears).
    await user.click(screen.getByRole('button', { name: 'Publish to Live' }));
    await waitFor(() => {
      expect(screen.queryByText(/Scenario sandbox:/)).not.toBeInTheDocument();
    });
    expect(publishCalls).toBe(2);
  });

  it('shows publish blockers with order links and disables Publish when blocked', async () => {
    const user = userEvent.setup();
    stubApi({
      'GET /api/v1/me': ok(plannerUser),
      'GET /api/v1/calendars': ok([plantCalendar]),
      'GET /api/v1/versions': ok([liveVersion, overtimeScenario]),
      'GET /api/v1/versions/2/timeline': ok(emptyTimeline),
      'GET /api/v1/versions/2/conflicts': ok([]),
      'GET /api/v1/versions/2/unscheduled-lots': ok([]),
      'GET /api/v1/versions/2/diff': ok(blockedDiff),
    });

    renderApp('/schedule?version=2');

    await user.click(await screen.findByRole('button', { name: 'Review diff & publish' }));
    expect(await screen.findByText('Publish blockers (1)')).toBeInTheDocument();
    expect(screen.getByText(/This machine is inactive\./)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Publish to Live' })).toBeDisabled();
  });

  it('lets a viewer inspect the diff without showing Publish controls', async () => {
    const user = userEvent.setup();
    stubApi({
      'GET /api/v1/me': ok(viewerUser),
      'GET /api/v1/calendars': ok([plantCalendar]),
      'GET /api/v1/versions': ok([liveVersion, overtimeScenario]),
      'GET /api/v1/versions/2/timeline': ok(emptyTimeline),
      'GET /api/v1/versions/2/conflicts': ok([]),
      'GET /api/v1/versions/2/unscheduled-lots': ok([]),
      'GET /api/v1/versions/2/diff': ok(cleanDiff),
    });

    renderApp('/schedule?version=2');

    await user.click(await screen.findByRole('button', { name: 'Review diff' }));
    expect(await screen.findByText('Scenario diff vs. Live')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Publish to Live' })).not.toBeInTheDocument();
  });
});
