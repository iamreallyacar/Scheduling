import { useMutation, useQueryClient } from '@tanstack/react-query';
import { NavLink, Outlet, useLocation } from 'react-router';
import { signOut } from '../api/generated/endpoints.gen';
import { problemOf } from '../api/problem';
import { isCurrentUserQuery, isDemoStatusQuery, queryKeys } from '../api/queryKeys';
import { forgetAntiforgeryToken } from '../api/request';
import { useSignedInUser } from '../auth/signedInUser';
import { suppressDemoAutoStart } from '../auth/signInLocation';
import { PlantTimeZoneProvider } from '../calendar/PlantTimeZoneProvider';
import { DemoBar } from '../demo/DemoBar';
import { DemoClockProvider } from '../demo/DemoClockProvider';
import { DemoFactoryFeed } from '../demo/DemoFactoryFeed';
import { useDemoStatus } from '../demo/useDemoStatus';
import { ProblemSummary } from '../forms/ProblemSummary';
import { PageErrorBoundary } from './PageErrorBoundary';

// The frame around every signed-in (or demo sandbox) page: navigation per module area, the user and sign-out.
export function AppShell() {
  const user = useSignedInUser();
  const demoStatus = useDemoStatus();
  const activeDemo = demoStatus.data?.active === true ? demoStatus.data : null;
  const isDemoMode = activeDemo !== null;
  const location = useLocation();
  const queryClient = useQueryClient();
  const signOutMutation = useMutation({
    mutationFn: signOut,
    meta: { skipsQueryRefresh: true },
    onSuccess: () => {
      suppressDemoAutoStart();
      forgetAntiforgeryToken();
      queryClient.setQueryData(queryKeys.currentUser, null);
      // Nothing loaded for this user may be shown to the next one.
      queryClient.removeQueries({ predicate: (query) => !isCurrentUserQuery(query) && !isDemoStatusQuery(query) });
    },
  });

  return (
    <DemoClockProvider>
      {activeDemo !== null ? <DemoBar idleTimeoutMinutes={activeDemo.idleTimeoutMinutes} /> : null}
      <header className="app-header" data-demo-mode={isDemoMode ? 'true' : undefined}>
        <span className="app-title">Tire Production Scheduler</span>
        <nav aria-label="Main">
          <NavLink to="/dashboard">Dashboard</NavLink>
          <NavLink to="/orders">Orders</NavLink>
          <NavLink to="/schedule">Schedule</NavLink>
          <NavLink to="/machines">Machines</NavLink>
          <NavLink to="/calendar">Calendar</NavLink>
          <NavLink to="/products">Products</NavLink>
        </nav>
        <div className="app-header-actions">
          <span className="app-user" data-role={user.role.toLowerCase()}>
            {user.name} ({user.role})
          </span>
          {!isDemoMode ? (
            <button
              type="button"
              className="app-sign-out"
              disabled={signOutMutation.isPending}
              onClick={() => {
                signOutMutation.mutate();
              }}
            >
              Sign out
            </button>
          ) : null}
        </div>
      </header>
      <main className="app-main">
        <ProblemSummary problem={problemOf(signOutMutation.error)} />
        {/* Keyed by address, so leaving a failed page by the navigation shows the next page. */}
        <PageErrorBoundary key={location.pathname}>
          <PlantTimeZoneProvider>
            <Outlet />
          </PlantTimeZoneProvider>
        </PageErrorBoundary>
      </main>
      {activeDemo !== null ? <DemoFactoryFeed /> : null}
    </DemoClockProvider>
  );
}
