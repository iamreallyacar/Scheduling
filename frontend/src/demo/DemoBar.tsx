import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useNavigate } from 'react-router';
import { problemOf } from '../api/problem';
import { isCurrentUserQuery, isDemoStatusQuery, queryKeys } from '../api/queryKeys';
import { forgetAntiforgeryToken } from '../api/request';
import { SIGN_IN_PATH } from '../auth/signInLocation';
import { ProblemSummary } from '../forms/ProblemSummary';
import { exitDemoSession, resetDemoSession } from './demoApi';

interface DemoBarProps {
  idleTimeoutMinutes: number;
}

/**
 * Compact bar shown at the top of the app shell while exploring a private in-memory demo sandbox.
 */
export function DemoBar({ idleTimeoutMinutes }: DemoBarProps) {
  const queryClient = useQueryClient();
  const navigate = useNavigate();

  const resetMutation = useMutation({
    mutationFn: resetDemoSession,
    meta: { skipsQueryRefresh: true },
    onSuccess: (status) => {
      queryClient.setQueryData(queryKeys.demoStatus, status);
      void queryClient.invalidateQueries({
        predicate: (query) => !isCurrentUserQuery(query) && !isDemoStatusQuery(query),
      });
    },
  });

  const exitMutation = useMutation({
    mutationFn: exitDemoSession,
    meta: { skipsQueryRefresh: true },
    onSuccess: () => {
      forgetAntiforgeryToken();
      queryClient.setQueryData(queryKeys.demoStatus, (prev: { idleTimeoutMinutes: number; maxSessions: number } | undefined) => ({
        enabled: true,
        active: false,
        idleTimeoutMinutes: prev?.idleTimeoutMinutes ?? idleTimeoutMinutes,
        maxSessions: prev?.maxSessions ?? 50,
        expiresAt: null,
      }));
      queryClient.setQueryData(queryKeys.currentUser, null);
      queryClient.removeQueries({ predicate: (query) => !isCurrentUserQuery(query) && !isDemoStatusQuery(query) });
      void navigate(SIGN_IN_PATH, { replace: true });
    },
  });

  const problem = problemOf(resetMutation.error ?? exitMutation.error);

  return (
    <div className="demo-bar" role="region" aria-label="Demo sandbox">
      <div className="demo-bar-info">
        <span className="demo-bar-badge">Demo Sandbox</span>
        <span className="demo-bar-text">
          Private in-memory plant · Master data read-only · Idle reset {idleTimeoutMinutes}m
        </span>
      </div>
      <div className="demo-bar-actions">
        <button
          type="button"
          className="demo-bar-button"
          disabled={resetMutation.isPending || exitMutation.isPending}
          onClick={() => {
            resetMutation.mutate();
          }}
        >
          {resetMutation.isPending ? 'Resetting…' : 'Reset Demo'}
        </button>
        <button
          type="button"
          className="demo-bar-button demo-bar-button-primary"
          disabled={resetMutation.isPending || exitMutation.isPending}
          onClick={() => {
            exitMutation.mutate();
          }}
        >
          Planner Sign In
        </button>
      </div>
      {problem ? (
        <div className="demo-bar-error">
          <ProblemSummary problem={problem} />
        </div>
      ) : null}
    </div>
  );
}
