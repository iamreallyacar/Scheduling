import { useEffect, useRef } from 'react';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { Navigate, Outlet, useLocation } from 'react-router';
import { problemOf } from '../api/problem';
import { queryKeys } from '../api/queryKeys';
import { forgetAntiforgeryToken } from '../api/request';
import { startDemoSession } from '../api/generated/endpoints.gen';
import { useDemoStatus } from '../demo/useDemoStatus';
import { ProblemSummary } from '../forms/ProblemSummary';
import { SignedInUserContext } from './signedInUser';
import { isDemoAutoStartSuppressed, SIGN_IN_PATH, type SignInLocationState } from './signInLocation';
import { useCurrentUser } from './useCurrentUser';

// Shows the pages inside it when signed in (or in a demo sandbox when Demo:Enabled is true);
// otherwise redirects to sign-in, which returns to the requested page afterwards.
export function RequireSession() {
  const currentUser = useCurrentUser();
  const demoStatus = useDemoStatus();
  const queryClient = useQueryClient();
  const location = useLocation();
  const autoStartAttempted = useRef(false);

  const startDemoMutation = useMutation({
    mutationFn: startDemoSession,
    meta: { skipsQueryRefresh: true },
    onSuccess: (status) => {
      forgetAntiforgeryToken();
      queryClient.setQueryData(queryKeys.demoStatus, status);
      void queryClient.invalidateQueries({ queryKey: queryKeys.currentUser });
    },
  });

  const needsAutoStart =
    currentUser.data === null
    && demoStatus.data?.enabled === true
    && !demoStatus.data.active
    && !isDemoAutoStartSuppressed()
    && !startDemoMutation.isError
    && !startDemoMutation.isSuccess;

  const waitingForDemoUser =
    startDemoMutation.isSuccess
    && demoStatus.data?.active === true
    && currentUser.data === null
    && !currentUser.isError;

  useEffect(() => {
    if (needsAutoStart && !autoStartAttempted.current && !startDemoMutation.isPending) {
      autoStartAttempted.current = true;
      startDemoMutation.mutate();
    }
  }, [needsAutoStart, startDemoMutation]);

  if (currentUser.isPending || demoStatus.isPending || needsAutoStart || startDemoMutation.isPending || waitingForDemoUser) {
    return <p className="page-message">Loading…</p>;
  }
  if (currentUser.isError) {
    return <ProblemSummary problem={problemOf(currentUser.error)} />;
  }
  if (startDemoMutation.isError) {
    return <ProblemSummary problem={problemOf(startDemoMutation.error)} />;
  }
  if (currentUser.data === null) {
    const state: SignInLocationState = { returnTo: location.pathname + location.search };
    return <Navigate to={SIGN_IN_PATH} state={state} replace />;
  }
  return (
    <SignedInUserContext value={currentUser.data}>
      <Outlet />
    </SignedInUserContext>
  );
}
