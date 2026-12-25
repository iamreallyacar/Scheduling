import { createContext, useContext, useEffect } from 'react';
import type { DemoClockResponse, DemoClockSpeed } from './demoApi';

export interface DemoClockContextValue {
  isDemoActive: boolean;
  clock: DemoClockResponse | null;
  virtualNowMs: number | null;
  interactionPaused: boolean;
  setSpeed: (speed: DemoClockSpeed) => void;
  isUpdatingSpeed: boolean;
  clockError: unknown;
  acquireInteractionPause: () => void;
  releaseInteractionPause: () => void;
}

function noop(): void {
  // Outside DemoClockProvider (e.g. non-demo standalone renders), clock actions are no-ops.
}

const FALLBACK_CLOCK: DemoClockContextValue = {
  isDemoActive: false,
  clock: null,
  virtualNowMs: null,
  interactionPaused: false,
  setSpeed: noop,
  isUpdatingSpeed: false,
  clockError: null,
  acquireInteractionPause: noop,
  releaseInteractionPause: noop,
};

export const DemoClockContext = createContext<DemoClockContextValue>(FALLBACK_CLOCK);

export function useDemoClock(): DemoClockContextValue {
  return useContext(DemoClockContext);
}

/**
 * Automatically pauses the virtual factory clock while `active` is true (e.g. dragging a lot
 * or editing a placement in the drawer) and resumes cleanly when `active` returns to false or unmounts.
 */
export function useDemoInteractionPause(active: boolean): void {
  const { isDemoActive, acquireInteractionPause, releaseInteractionPause } = useDemoClock();

  useEffect(() => {
    if (!active || !isDemoActive) {
      return;
    }
    acquireInteractionPause();
    return () => {
      releaseInteractionPause();
    };
  }, [active, isDemoActive, acquireInteractionPause, releaseInteractionPause]);
}
