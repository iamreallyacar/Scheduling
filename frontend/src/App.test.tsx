import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { DashboardResponse, ProductResponse } from './api/generated';
import { ANTIFORGERY_HEADER, ANTIFORGERY_TOKEN, adminUser, stubApi } from './testing/fakeApi';
import { renderApp } from './testing/renderApp';

const emptyDashboard: DashboardResponse = {
  dueSoonUntil: '2026-12-08',
  overdueOrders: [],
  dueSoonOrders: [],
  unscheduledLotCount: 0,
  conflictedPlacementCount: 0,
  downMachines: [],
};

describe('App', () => {
  it('AC_240 opens the dashboard at the start address and offers the module areas', async () => {
    stubApi({
      'GET /api/v1/me': () => ({ status: 200, body: adminUser }),
      'GET /api/v1/versions/live/dashboard': () => ({ status: 200, body: emptyDashboard }),
    });
    renderApp('/');

    expect(await screen.findByRole('heading', { name: 'Dashboard - Live' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Dashboard' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Machines' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Products' })).toBeInTheDocument();
  });

  it('AC_229 shows an error and keeps the navigation when a page fails while it is drawn', async () => {
    // React logs the error it hands to the boundary; the test expects it.
    vi.spyOn(console, 'error').mockImplementation(() => undefined);
    stubApi({
      'GET /api/v1/me': () => ({ status: 200, body: adminUser }),
      'GET /api/v1/resource-types': () => ({ status: 200, body: [] }),
      // A machine without its fields cannot be drawn.
      'GET /api/v1/resources': () => ({ status: 200, body: [null] }),
    });
    renderApp('/machines');

    expect(await screen.findByRole('alert')).toHaveTextContent('Something went wrong in the app');
    expect(screen.getByRole('link', { name: 'Products' })).toBeInTheDocument();
  });

  it('says so when a page does not exist', async () => {
    stubApi({ 'GET /api/v1/me': () => ({ status: 200, body: adminUser }) });
    renderApp('/no-such-page');

    expect(await screen.findByText('This page does not exist.')).toBeInTheDocument();
  });

  it('AC_7 AC_164 fetches the antiforgery token once across writes and refreshes active page data without refetching /me', async () => {
    const user = userEvent.setup();
    const products: ProductResponse[] = [];
    const requests = stubApi({
      'GET /api/v1/me': () => ({ status: 200, body: adminUser }),
      'GET /api/v1/products': () => ({ status: 200, body: [...products] }),
      'POST /api/v1/products': (req) => {
        const created: ProductResponse = { id: 1, spec: null, ...(req.body as { code: string; name: string }) };
        products.push(created);
        return { status: 201, body: created };
      },
      'DELETE /api/v1/products/1': () => {
        products.splice(0, products.length);
        return { status: 204 };
      },
    });

    renderApp('/products');
    await user.click(await screen.findByRole('button', { name: 'Add product' }));

    await user.type(screen.getByLabelText('Code'), 'P-100');
    await user.type(screen.getByLabelText('Name'), 'Passenger 100');
    await user.click(screen.getByRole('button', { name: 'Save' }));

    expect(await screen.findByText('P-100')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Delete P-100' }));
    await waitFor(() => {
      expect(screen.queryByText('P-100')).not.toBeInTheDocument();
    });

    const tokenFetches = requests.filter((r) => r.method === 'GET' && r.path === '/api/v1/auth/antiforgery-token');
    expect(tokenFetches).toHaveLength(1);
    const writes = requests.filter((r) => r.method === 'POST' || r.method === 'DELETE');
    expect(writes).toHaveLength(2);
    for (const write of writes) {
      expect(write.headers.get(ANTIFORGERY_HEADER)).toBe(ANTIFORGERY_TOKEN);
    }
    const meFetches = requests.filter((r) => r.method === 'GET' && r.path === '/api/v1/me');
    expect(meFetches).toHaveLength(1);
  });

  it('shows an error alert when the API is unreachable', async () => {
    const baseFetch = stubApi({
      'GET /api/v1/me': () => ({ status: 200, body: adminUser }),
    });
    const originalFetch = globalThis.fetch;
    vi.stubGlobal('fetch', (input: RequestInfo | URL, init?: RequestInit) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.toString() : input.url;
      if (url.includes('/api/v1/versions/live/dashboard')) {
        return Promise.reject(new TypeError('Failed to fetch'));
      }
      return originalFetch(input, init);
    });

    renderApp('/');

    expect(await screen.findByRole('alert')).toBeInTheDocument();
    expect(baseFetch.length).toBeGreaterThan(0);
  });
});
