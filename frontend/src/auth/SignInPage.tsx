import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useState, type SyntheticEvent } from 'react';
import { Navigate, useLocation } from 'react-router';
import { signIn } from '../api/generated/endpoints.gen';
import { problemOf } from '../api/problem';
import { queryKeys } from '../api/queryKeys';
import { forgetAntiforgeryToken } from '../api/request';
import { startDemoSession } from '../api/generated/endpoints.gen';
import { useDemoStatus } from '../demo/useDemoStatus';
import { TextField } from '../forms/Fields';
import { ProblemSummary } from '../forms/ProblemSummary';
import { clearDemoAutoStartSuppression, returnPathFrom } from './signInLocation';
import { useCurrentUser } from './useCurrentUser';

export function SignInPage() {
  const queryClient = useQueryClient();
  const location = useLocation();
  const currentUser = useCurrentUser();
  const demoStatus = useDemoStatus();
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');

  const signInMutation = useMutation({
    mutationFn: signIn,
    onSuccess: (user) => {
      clearDemoAutoStartSuppression();
      forgetAntiforgeryToken();
      queryClient.setQueryData(queryKeys.currentUser, user);
      void queryClient.invalidateQueries({ queryKey: queryKeys.demoStatus });
    },
  });

  const enterDemoMutation = useMutation({
    mutationFn: startDemoSession,
    meta: { skipsQueryRefresh: true },
    onSuccess: (status) => {
      clearDemoAutoStartSuppression();
      forgetAntiforgeryToken();
      queryClient.setQueryData(queryKeys.demoStatus, status);
      void queryClient.invalidateQueries({ queryKey: queryKeys.currentUser });
    },
  });

  const problem = problemOf(signInMutation.error ?? enterDemoMutation.error);

  if (currentUser.data) {
    return <Navigate to={returnPathFrom(location.state)} replace />;
  }

  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    signInMutation.mutate({ email, password });
  };

  return (
    <main className="sign-in">
      <div className="sign-in-card">
        <div className="sign-in-brand">
          <h1>Tire Production Scheduler</h1>
          <p className="sign-in-subtitle">Production planning workspace</p>
        </div>
        <form onSubmit={submit} noValidate>
          <h2>Sign in</h2>
          <ProblemSummary problem={problem} />
          <TextField label="Email" name="email" type="email" autoComplete="username" value={email} onChange={setEmail} problem={problem} />
          <TextField label="Password" name="password" type="password" autoComplete="current-password" value={password} onChange={setPassword} problem={problem} />
          <button type="submit" disabled={signInMutation.isPending || enterDemoMutation.isPending}>
            Sign in
          </button>
          {demoStatus.data?.enabled ? (
            <button
              type="button"
              className="sign-in-demo-button"
              disabled={signInMutation.isPending || enterDemoMutation.isPending}
              onClick={() => {
                enterDemoMutation.mutate();
              }}
            >
              Try Interactive Demo
            </button>
          ) : null}
        </form>
      </div>
    </main>
  );
}
