import { useMutation, useQueryClient, type Query } from '@tanstack/react-query';
import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import type { DemoClockResponse, DemoClockSpeed, DemoFactoryEventResponse } from '../api/generated';
import {
  autoRescheduleDemoConflicts,
  fixDemoConflictsManually,
  getDemoStatus,
  updateDemoClock,
} from '../api/generated/endpoints.gen';
import { queryKeys } from '../api/queryKeys';
import { DemoClockContext, DemoClockTickContext, type DemoClockContextValue } from './demoClockContext';
import { useDemoStatus } from './useDemoStatus';

const FAST_INTERPOLATION_MS = 100;
const REALTIME_INTERPOLATION_MS = 1_000;
const FAST_SYNC_MS = 2_000;
const REALTIME_SYNC_MS = 15_000;
const EMPTY_EVENTS: readonly DemoFactoryEventResponse[] = [];

function isLiveOperationalQuery(query: Query): boolean {
  const area = query.queryKey[0];
  return area === 'versions' || area === 'resources' || area === 'orders';
}

/**
 * Maintains client-side interpolation of the server-authoritative demo virtual clock,
 * periodic operational state sync while running, factory event feed state, and automatic
 * pause/resume during drag/drawer edits.
 */
export function DemoClockProvider({ children }: { children: ReactNode }) {
  const queryClient = useQueryClient();
  const demoStatus = useDemoStatus();
  const isDemoActive = demoStatus.data?.active === true;
  const clock = isDemoActive ? (demoStatus.data?.clock ?? null) : null;
  const demoEvents = isDemoActive ? (demoStatus.data?.demoEvents ?? null) : null;
  const events = demoEvents?.events ?? EMPTY_EVENTS;
  const autoPilot = demoEvents?.autoPilot ?? false;
  const pendingRushOrder = demoEvents?.pendingRushOrder ?? null;
  const pendingConflict = demoEvents?.pendingConflict ?? null;
  const hasPendingPreviewOrHighlight =
    pendingRushOrder !== null || pendingConflict?.autoPilotResolving === true;

  const [localInteractionPaused, setLocalInteractionPaused] = useState(false);
  const [focusedLotId, setFocusedLotId] = useState<number | null>(null);

  const interactionCountRef = useRef(0);
  const pauseSeqRef = useRef(0);
  const isDemoActiveRef = useRef(isDemoActive);
  const syncInFlightRef = useRef(false);

  useEffect(() => {
    isDemoActiveRef.current = isDemoActive;
  }, [isDemoActive]);

  const invalidateOperational = useCallback(() => {
    void queryClient.invalidateQueries({ predicate: isLiveOperationalQuery });
  }, [queryClient]);

  const speedMutation = useMutation({
    mutationFn: (speed: DemoClockSpeed) => updateDemoClock({ speed }),
    meta: { skipsQueryRefresh: true },
    onSuccess: (status) => {
      queryClient.setQueryData(queryKeys.demoStatus, status);
      invalidateOperational();
    },
  });

  const autoPilotMutation = useMutation({
    mutationFn: (enabled: boolean) => updateDemoClock({ autoPilot: enabled }),
    meta: { skipsQueryRefresh: true },
    onSuccess: (status) => {
      queryClient.setQueryData(queryKeys.demoStatus, status);
      invalidateOperational();
    },
  });

  const autoRescheduleMutation = useMutation({
    mutationFn: autoRescheduleDemoConflicts,
    meta: { skipsQueryRefresh: true },
    onSuccess: (status) => {
      queryClient.setQueryData(queryKeys.demoStatus, status);
      invalidateOperational();
    },
  });

  const fixManuallyMutation = useMutation({
    mutationFn: fixDemoConflictsManually,
    meta: { skipsQueryRefresh: true },
    onSuccess: (status) => {
      queryClient.setQueryData(queryKeys.demoStatus, status);
      invalidateOperational();
    },
  });

  const clockKey =
    clock === null
      ? null
      : `${clock.virtualNow}|${clock.speed}|${String(clock.speedMultiplier)}|${String(clock.interactionPaused)}|${String(clock.eventPaused)}|${String(localInteractionPaused)}`;

  // Periodic server sync while running (or while a rush-order preview / auto-pilot highlight is pending).
  useEffect(() => {
    if (!isDemoActive || clock === null || (!clock.isRunning && !hasPendingPreviewOrHighlight) || localInteractionPaused) {
      return;
    }

    const syncMs = hasPendingPreviewOrHighlight || clock.speedMultiplier >= 60 ? FAST_SYNC_MS : REALTIME_SYNC_MS;
    const timer = setInterval(() => {
      if (syncInFlightRef.current) {
        return;
      }
      syncInFlightRef.current = true;
      void getDemoStatus()
        .then((freshStatus) => {
          queryClient.setQueryData(queryKeys.demoStatus, freshStatus);
          if (freshStatus.active) {
            invalidateOperational();
          } else if (freshStatus.enabled) {
            // Sandbox expired or was LRU-evicted; clear cached demo user so RequireSession recovers cleanly.
            queryClient.setQueryData(queryKeys.currentUser, null);
          }
        })
        .catch(() => {
          // Transient sync errors are ignored; next tick retries cleanly.
        })
        .finally(() => {
          syncInFlightRef.current = false;
        });
    }, syncMs);

    return () => {
      clearInterval(timer);
    };
  }, [clock, hasPendingPreviewOrHighlight, invalidateOperational, isDemoActive, localInteractionPaused, queryClient]);

  const acquireInteractionPause = useCallback(() => {
    interactionCountRef.current += 1;
    if (interactionCountRef.current === 1 && isDemoActiveRef.current) {
      setLocalInteractionPaused(true);
      const seq = ++pauseSeqRef.current;
      void updateDemoClock({ interactionPaused: true })
        .then((status) => {
          if (pauseSeqRef.current === seq) {
            queryClient.setQueryData(queryKeys.demoStatus, status);
          }
        })
        .catch(() => {
          // Keep local pause active even if the request fails.
        });
    }
  }, [queryClient]);

  const releaseInteractionPause = useCallback(() => {
    interactionCountRef.current = Math.max(0, interactionCountRef.current - 1);
    if (interactionCountRef.current === 0) {
      setLocalInteractionPaused(false);
      if (isDemoActiveRef.current) {
        const seq = ++pauseSeqRef.current;
        void updateDemoClock({ interactionPaused: false })
          .then((status) => {
            if (pauseSeqRef.current === seq) {
              queryClient.setQueryData(queryKeys.demoStatus, status);
              invalidateOperational();
            }
          })
          .catch(() => {
            // Re-sync status so server interactionPaused doesn't stay stuck.
            void getDemoStatus()
              .then((fresh) => {
                if (pauseSeqRef.current === seq) {
                  queryClient.setQueryData(queryKeys.demoStatus, fresh);
                }
              })
              .catch(() => {
                // Ignored; next user action will reconcile.
              });
          });
      }
    }
  }, [invalidateOperational, queryClient]);

  const setSpeed = useCallback(
    (speed: DemoClockSpeed) => {
      speedMutation.mutate(speed);
    },
    [speedMutation],
  );

  const setAutoPilot = useCallback(
    (enabled: boolean) => {
      autoPilotMutation.mutate(enabled);
    },
    [autoPilotMutation],
  );

  const autoReschedule = useCallback(() => {
    autoRescheduleMutation.mutate();
  }, [autoRescheduleMutation]);

  const fixManually = useCallback(() => {
    fixManuallyMutation.mutate();
  }, [fixManuallyMutation]);

  const requestFocusLot = useCallback((lotId: number) => {
    setFocusedLotId(lotId);
  }, []);

  const clearFocusLot = useCallback(() => {
    setFocusedLotId(null);
  }, []);

  const value = useMemo<DemoClockContextValue>(
    () => ({
      isDemoActive,
      clock,
      interactionPaused: (clock?.interactionPaused ?? false) || localInteractionPaused,
      eventPaused: clock?.eventPaused ?? false,
      autoPilot,
      events,
      pendingRushOrder,
      pendingConflict,
      focusedLotId,
      requestFocusLot,
      clearFocusLot,
      setSpeed,
      setAutoPilot,
      autoReschedule,
      fixManually,
      isUpdatingSpeed: speedMutation.isPending || autoPilotMutation.isPending,
      isResolvingConflict: autoRescheduleMutation.isPending || fixManuallyMutation.isPending,
      clockError: speedMutation.error ?? autoPilotMutation.error ?? autoRescheduleMutation.error ?? fixManuallyMutation.error,
      acquireInteractionPause,
      releaseInteractionPause,
    }),
    [
      acquireInteractionPause,
      autoPilot,
      autoPilotMutation.error,
      autoPilotMutation.isPending,
      autoReschedule,
      autoRescheduleMutation.error,
      autoRescheduleMutation.isPending,
      clearFocusLot,
      clock,
      events,
      fixManually,
      fixManuallyMutation.error,
      fixManuallyMutation.isPending,
      focusedLotId,
      isDemoActive,
      localInteractionPaused,
      pendingConflict,
      pendingRushOrder,
      releaseInteractionPause,
      requestFocusLot,
      setAutoPilot,
      setSpeed,
      speedMutation.error,
      speedMutation.isPending,
    ],
  );

  return (
    <DemoClockContext value={value}>
      <DemoClockTickProvider clock={clock} clockKey={clockKey} localInteractionPaused={localInteractionPaused}>
        {children}
      </DemoClockTickProvider>
    </DemoClockContext>
  );
}

interface DemoClockTickProviderProps {
  clock: DemoClockResponse | null;
  clockKey: string | null;
  localInteractionPaused: boolean;
  children: ReactNode;
}

/** Isolates high-frequency virtual clock interpolation from low-frequency DemoClockContext consumers. */
function DemoClockTickProvider({ clock, clockKey, localInteractionPaused, children }: DemoClockTickProviderProps) {
  const [tick, setTick] = useState<{ key: string; virtualNowMs: number } | null>(null);

  useEffect(() => {
    if (clock === null || clockKey === null) {
      return;
    }

    const effectiveMultiplier = clock.isRunning && !localInteractionPaused ? clock.speedMultiplier : 0;
    if (effectiveMultiplier <= 0) {
      return;
    }

    const anchorVirtualMs = Date.parse(clock.virtualNow);
    const anchorClientMs = Date.now();
    const tickMs = effectiveMultiplier >= 60 ? FAST_INTERPOLATION_MS : REALTIME_INTERPOLATION_MS;
    const timer = setInterval(() => {
      const elapsedMs = Math.max(0, Date.now() - anchorClientMs);
      setTick({ key: clockKey, virtualNowMs: anchorVirtualMs + elapsedMs * effectiveMultiplier });
    }, tickMs);

    return () => {
      clearInterval(timer);
    };
  }, [clock, clockKey, localInteractionPaused]);

  const virtualNowMs =
    clock === null ? null : tick !== null && tick.key === clockKey ? tick.virtualNowMs : Date.parse(clock.virtualNow);

  return <DemoClockTickContext value={virtualNowMs}>{children}</DemoClockTickContext>;
}
