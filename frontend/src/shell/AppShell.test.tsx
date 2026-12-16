import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router';
import type { DashboardResponse } from '../api/generated';
import { adminUser, plannerUser, stubApi, viewerUser } from '../testing/fakeApi';
import { renderApp } from '../testing/renderApp';
import { PageFrame } from './PageFrame';

const emptyDashboard: DashboardResponse = {
  dueSoonUntil: '2026-12-08',
  overdueOrders: [],
  dueSoonOrders: [],
  unscheduledLotCount: 0,
  conflictedPlacementCount: 0,
  downMachines: [],
};

describe('AppShell and hybrid layout', () => {
  it('marks only the active navigation link as current page as the user navigates', async () => {
    stubApi({
      'GET /api/v1/me': () => ({ status: 200, body: adminUser }),
      'GET /api/v1/versions/live/dashboard': () => ({ status: 200, body: emptyDashboard }),
      'GET /api/v1/products': () => ({ status: 200, body: [] }),
    });
    const user = userEvent.setup();
    renderApp('/dashboard');

    const nav = await screen.findByRole('navigation', { name: 'Main' });
    expect(within(nav).getByRole('link', { name: 'Dashboard' })).toHaveAttribute('aria-current', 'page');
    expect(within(nav).getByRole('link', { name: 'Products' })).not.toHaveAttribute('aria-current');

    await user.click(within(nav).getByRole('link', { name: 'Products' }));

    expect(await screen.findByRole('heading', { name: 'Products' })).toBeInTheDocument();
    expect(within(nav).getByRole('link', { name: 'Products' })).toHaveAttribute('aria-current', 'page');
    expect(within(nav).getByRole('link', { name: 'Dashboard' })).not.toHaveAttribute('aria-current');
  });

  it.each([adminUser, plannerUser, viewerUser])('shows the signed-in user badge for $role', async (currentUser) => {
    stubApi({
      'GET /api/v1/me': () => ({ status: 200, body: currentUser }),
      'GET /api/v1/versions/live/dashboard': () => ({ status: 200, body: emptyDashboard }),
    });
    renderApp('/dashboard');

    expect(await screen.findByText(`${currentUser.name} (${currentUser.role})`)).toBeInTheDocument();
  });

  it('renders child routes in both standard and wide PageFrame modes', () => {
    const { rerender } = render(
      <MemoryRouter initialEntries={['/view']}>
        <Routes>
          <Route element={<PageFrame width="standard" />}>
            <Route path="/view" element={<h1>Standard view</h1>} />
          </Route>
        </Routes>
      </MemoryRouter>,
    );

    expect(screen.getByRole('heading', { name: 'Standard view' })).toBeInTheDocument();

    rerender(
      <MemoryRouter initialEntries={['/view']}>
        <Routes>
          <Route element={<PageFrame width="wide" />}>
            <Route path="/view" element={<h1>Wide timeline</h1>} />
          </Route>
        </Routes>
      </MemoryRouter>,
    );

    expect(screen.getByRole('heading', { name: 'Wide timeline' })).toBeInTheDocument();
  });
});
