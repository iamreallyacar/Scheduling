import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ScheduleVersionResponse } from '../api/generated';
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

const ok = <T,>(body: T) => () => ({ status: 200, body });

describe('scenario switcher bar', () => {
  it('lets a planner switch to a scenario, shows the non-live banner, and supports create, rename, and delete', async () => {
    const user = userEvent.setup();
    let versions: ScheduleVersionResponse[] = [liveVersion, overtimeScenario];
    const requests = stubApi({
      'GET /api/v1/me': ok(plannerUser),
      'GET /api/v1/calendars': ok([plantCalendar]),
      'GET /api/v1/versions': () => ({ status: 200, body: versions }),
      'GET /api/v1/versions/live/timeline': ok(emptyTimeline),
      'GET /api/v1/versions/live/conflicts': ok([]),
      'GET /api/v1/versions/live/unscheduled-lots': ok([]),
      'GET /api/v1/versions/2/timeline': ok(emptyTimeline),
      'GET /api/v1/versions/2/conflicts': ok([]),
      'GET /api/v1/versions/2/unscheduled-lots': ok([]),
      'GET /api/v1/versions/3/timeline': ok(emptyTimeline),
      'GET /api/v1/versions/3/conflicts': ok([]),
      'GET /api/v1/versions/3/unscheduled-lots': ok([]),
      'POST /api/v1/versions': (req) => {
        const body = req.body as { name: string };
        const created: ScheduleVersionResponse = {
          id: 3,
          name: body.name,
          isLive: false,
          actions: { canRename: true, canDelete: true },
        };
        versions = [...versions, created];
        return { status: 201, body: created };
      },
      'PUT /api/v1/versions/3': (req) => {
        const body = req.body as { name: string };
        const updated: ScheduleVersionResponse = {
          id: 3,
          name: body.name,
          isLive: false,
          actions: { canRename: true, canDelete: true },
        };
        versions = versions.map((v) => (v.id === 3 ? updated : v));
        return { status: 200, body: updated };
      },
      'DELETE /api/v1/versions/3': () => {
        versions = versions.filter((v) => v.id !== 3);
        return { status: 204 };
      },
    });

    renderApp('/schedule');

    // On Live, Rename and Delete are not shown and there is no sandbox banner.
    const select = await screen.findByRole('combobox', { name: 'Schedule version' });
    expect(screen.queryByRole('button', { name: 'Rename' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Delete' })).not.toBeInTheDocument();
    expect(screen.queryByText(/Scenario sandbox:/)).not.toBeInTheDocument();

    // Switch to existing scenario -> sandbox banner appears.
    await user.selectOptions(select, '2');
    expect(await screen.findByText(/Scenario sandbox: Overtime Plan/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Rename' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Delete' })).toBeInTheDocument();

    // Create a new scenario -> switches to it.
    await user.click(screen.getByRole('button', { name: 'New scenario' }));
    await user.type(screen.getByLabelText('Scenario name'), 'Weekend Shift');
    await user.click(screen.getByRole('button', { name: 'Create scenario' }));
    expect(await screen.findByText(/Scenario sandbox: Weekend Shift/)).toBeInTheDocument();

    // Rename the new scenario.
    await user.click(screen.getByRole('button', { name: 'Rename' }));
    const renameInput = screen.getByLabelText('New name');
    await user.clear(renameInput);
    await user.type(renameInput, 'Weekend Shift v2');
    await user.click(screen.getByRole('button', { name: 'Save name' }));
    expect(await screen.findByText(/Scenario sandbox: Weekend Shift v2/)).toBeInTheDocument();

    // Delete the scenario -> switches back to Live.
    await user.click(screen.getByRole('button', { name: 'Delete' }));
    await user.click(screen.getByRole('button', { name: 'Confirm delete' }));
    await waitFor(() => {
      expect(screen.queryByText(/Scenario sandbox:/)).not.toBeInTheDocument();
    });
    expect(requests.some((r) => r.method === 'DELETE' && r.path === '/api/v1/versions/3')).toBe(true);
  });

  it('gives viewers read-only switching with no create, rename, or delete buttons', async () => {
    const user = userEvent.setup();
    stubApi({
      'GET /api/v1/me': ok(viewerUser),
      'GET /api/v1/calendars': ok([plantCalendar]),
      'GET /api/v1/versions': ok([liveVersion, overtimeScenario]),
      'GET /api/v1/versions/live/timeline': ok(emptyTimeline),
      'GET /api/v1/versions/live/conflicts': ok([]),
      'GET /api/v1/versions/live/unscheduled-lots': ok([]),
      'GET /api/v1/versions/2/timeline': ok(emptyTimeline),
      'GET /api/v1/versions/2/conflicts': ok([]),
      'GET /api/v1/versions/2/unscheduled-lots': ok([]),
    });

    renderApp('/schedule');

    const select = await screen.findByRole('combobox', { name: 'Schedule version' });
    await user.selectOptions(select, '2');
    expect(await screen.findByText(/Scenario sandbox: Overtime Plan/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'New scenario' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Rename' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Delete' })).not.toBeInTheDocument();
  });
});
