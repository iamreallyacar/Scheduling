import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useNavigate } from 'react-router';
import type { DemoClockSpeed } from '../api/generated';
import { exitDemoSession, resetDemoSession } from '../api/generated/endpoints.gen';
import { problemOf } from '../api/problem';
import { isCurrentUserQuery, isDemoStatusQuery, queryKeys } from '../api/queryKeys';
import { forgetAntiforgeryToken } from '../api/request';
import { SIGN_IN_PATH, suppressDemoAutoStart } from '../auth/signInLocation';
import { useCalendars } from '../calendar/calendarQueries';
import { DISPLAY_LOCALE } from '../calendar/plantClock';
import { ProblemSummary } from '../forms/ProblemSummary';
import { useDemoClock, useDemoVirtualNowMs } from './demoClockContext';

interface DemoBarProps {
  idleTimeoutMinutes: number;
}

const SPEED_OPTIONS: readonly { speed: DemoClockSpeed; label: string }[] = [
  { speed: 'Paused', label: 'Pause' },
  { speed: 'RealTime', label: '1×' },
  { speed: 'Fast', label: 'Fast' },
  { speed: 'TimeLapse', label: 'Time-lapse' },
];

function formatVirtualClock(ms: number, timeZone: string): string {
  return new Intl.DateTimeFormat(DISPLAY_LOCALE, {
    timeZone,
    weekday: 'short',
    month: 'short',
    day: 'numeric',
    hour: '2-digit',
    minute: '2-digit',
    hour12: false,
  }).format(new Date(ms));
}

function DemoClockReadout({ fallbackIso, timeZone }: { fallbackIso: string; timeZone: string }) {
  const virtualNowMs = useDemoVirtualNowMs();
  const displayMs = virtualNowMs ?? Date.parse(fallbackIso);
  return (
    <span className="demo-clock-time" data-testid="demo-clock-time">
      {formatVirtualClock(displayMs, timeZone)}
    </span>
  );
}

/**
 * Compact bar shown at the top of the app shell while exploring a private in-memory demo sandbox,
 * including the virtual factory clock readout and speed controls.
 */
export function DemoBar({ idleTimeoutMinutes }: DemoBarProps) {
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const calendars = useCalendars();
  const timeZone = calendars.data?.[0]?.timeZone ?? 'UTC';
  const {
    clock,
    interactionPaused,
    eventPaused,
    autoPilot,
    setSpeed,
    setAutoPilot,
    isUpdatingSpeed,
    clockError,
  } = useDemoClock();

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
      suppressDemoAutoStart();
      forgetAntiforgeryToken();
      queryClient.setQueryData(queryKeys.demoStatus, (prev: { idleTimeoutMinutes: number; maxSessions: number } | undefined) => ({
        enabled: true,
        active: false,
        idleTimeoutMinutes: prev?.idleTimeoutMinutes ?? idleTimeoutMinutes,
        maxSessions: prev?.maxSessions ?? 50,
        expiresAt: null,
        clock: null,
      }));
      queryClient.setQueryData(queryKeys.currentUser, null);
      queryClient.removeQueries({ predicate: (query) => !isCurrentUserQuery(query) && !isDemoStatusQuery(query) });
      void navigate(SIGN_IN_PATH, { replace: true });
    },
  });

  const problem = problemOf(resetMutation.error ?? exitMutation.error ?? clockError);
  const busy = resetMutation.isPending || exitMutation.isPending;

  return (
    <div className="demo-bar" role="region" aria-label="Demo sandbox">
      <div className="demo-bar-info">
        <span className="demo-bar-badge">Demo Sandbox</span>
        <span className="demo-bar-text">
          Private in-memory plant · Master data read-only · Idle reset {idleTimeoutMinutes}m
        </span>
      </div>
      {clock !== null ? (
        <div className="demo-clock" role="group" aria-label="Virtual factory clock">
          <DemoClockReadout fallbackIso={clock.virtualNow} timeZone={timeZone} />
          {eventPaused ? (
            <span className="demo-clock-paused-tag demo-clock-conflict-tag" role="status">
              Paused: conflict
            </span>
          ) : interactionPaused ? (
            <span className="demo-clock-paused-tag" role="status">
              Paused while editing
            </span>
          ) : null}
          <div className="demo-clock-speeds">
            {SPEED_OPTIONS.map((option) => (
              <button
                key={option.speed}
                type="button"
                className="demo-bar-button demo-clock-speed-btn"
                aria-pressed={clock.speed === option.speed}
                disabled={busy || isUpdatingSpeed}
                onClick={() => {
                  setSpeed(option.speed);
                }}
              >
                {option.label}
              </button>
            ))}
          </div>
          <button
            type="button"
            className="demo-bar-button demo-clock-speed-btn demo-autopilot-btn"
            aria-pressed={autoPilot}
            disabled={busy || isUpdatingSpeed}
            title="Auto-pilot briefly highlights breakdown conflicts before auto-rescheduling and continuing playback."
            onClick={() => {
              setAutoPilot(!autoPilot);
            }}
          >
            Auto-pilot
          </button>
        </div>
      ) : null}
      <div className="demo-bar-actions">
        <button
          type="button"
          className="demo-bar-button"
          disabled={busy}
          onClick={() => {
            resetMutation.mutate();
          }}
        >
          {resetMutation.isPending ? 'Resetting…' : 'Reset Demo'}
        </button>
        <button
          type="button"
          className="demo-bar-button demo-bar-button-primary"
          disabled={busy}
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
