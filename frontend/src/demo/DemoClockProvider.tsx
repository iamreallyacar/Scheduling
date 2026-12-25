import { useMutation, useQueryClient, type Query } from '@tanstack/react-query';
import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { queryKeys } from '../api/queryKeys';
import { getDemoStatus, updateDemoClock, type DemoClockSpeed } from './demoApi';
import { DemoClockContext, type DemoClockContextValue } from './demoClockContext';
import { useDemoStatus } from './useDemoStatus';

const FAST_INTERPOLATION_MS = 100;
const REALTIME_INTERPOLATION_MS = 1_000;
const FAST_SYNC_MS = 2_000;
const REALTIME_SYNC_MS = 15_000;

function isLiveOperationalQuery(query: Query): boolean {
  const area = query.queryKey[0];
  return area === 'versions' || area === 'resources' || area === 'orders';
}

/**
 * Maintains client-side interpolation of the server-authoritative demo virtual clock,
 * periodic operational state sync while running, and automatic pause/resume during drag/drawer edits.
 */
export function DemoClockProvider({ children }: { children: ReactNode }) {
  const queryClient = useQueryClient();
  const demoStatus = useDemoStatus();
  const isDemoActive = demoStatus.data?.active === true;
  const clock = isDemoActive ? (demoStatus.data?.clock ?? null) : null;

  const [localInteractionPaused, setLocalInteractionPaused] = useState(false);
  const [tick, setTick] = useState<{ key: string; virtualNowMs: number } | null>(null);

  const interactionCountRef = useRef(0);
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

  const clockKey =
    clock === null
      ? null
      : `${clock.virtualNow}|${clock.speed}|${String(clock.speedMultiplier)}|${String(clock.interactionPaused)}|${String(localInteractionPaused)}`;

  // Smooth client-side interpolation anchored to each authoritative server clock snapshot.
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

  // Periodic server sync while running so automatic lot starts/completions, unavailabilities,
  // and KPIs stay live across Timeline, Dashboard, Orders, and Machines.
  useEffect(() => {
    if (!isDemoActive || clock === null || !clock.isRunning || localInteractionPaused) {
      return;
    }

    const syncMs = clock.speedMultiplier >= 60 ? FAST_SYNC_MS : REALTIME_SYNC_MS;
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
  }, [clock, invalidateOperational, isDemoActive, localInteractionPaused, queryClient]);

  const acquireInteractionPause = useCallback(() => {
    interactionCountRef.current += 1;
    if (interactionCountRef.current === 1 && isDemoActiveRef.current) {
      setLocalInteractionPaused(true);
      void updateDemoClock({ interactionPaused: true })
        .then((status) => {
          queryClient.setQueryData(queryKeys.demoStatus, status);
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
        void updateDemoClock({ interactionPaused: false })
          .then((status) => {
            queryClient.setQueryData(queryKeys.demoStatus, status);
            invalidateOperational();
          })
          .catch(() => {
            // Next status sync will reconcile.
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

  const virtualNowMs =
    clock === null ? null : tick !== null && tick.key === clockKey ? tick.virtualNowMs : Date.parse(clock.virtualNow);

  const value = useMemo<DemoClockContextValue>(
    () => ({
      isDemoActive,
      clock,
      virtualNowMs,
      interactionPaused: (clock?.interactionPaused ?? false) || localInteractionPaused,
      setSpeed,
      isUpdatingSpeed: speedMutation.isPending,
      clockError: speedMutation.error,
      acquireInteractionPause,
      releaseInteractionPause,
    }),
    [
      acquireInteractionPause,
      clock,
      isDemoActive,
      localInteractionPaused,
      releaseInteractionPause,
      setSpeed,
      speedMutation.error,
      speedMutation.isPending,
      virtualNowMs,
    ],
  );

  return <DemoClockContext value={value}>{children}</DemoClockContext>;
}
