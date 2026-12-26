import { createContext, useContext, useEffect } from 'react';
import type {
  DemoClockResponse,
  DemoClockSpeed,
  DemoFactoryEventResponse,
  DemoPendingConflictResponse,
  DemoPendingRushOrderResponse,
} from '../api/generated';

export interface DemoClockContextValue {
  isDemoActive: boolean;
  clock: DemoClockResponse | null;
  interactionPaused: boolean;
  eventPaused: boolean;
  autoPilot: boolean;
  events: readonly DemoFactoryEventResponse[];
  pendingRushOrder: DemoPendingRushOrderResponse | null;
  pendingConflict: DemoPendingConflictResponse | null;
  focusedLotId: number | null;
  requestFocusLot: (lotId: number) => void;
  clearFocusLot: () => void;
  setSpeed: (speed: DemoClockSpeed) => void;
  setAutoPilot: (enabled: boolean) => void;
  autoReschedule: () => void;
  fixManually: () => void;
  isUpdatingSpeed: boolean;
  isResolvingConflict: boolean;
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
  interactionPaused: false,
  eventPaused: false,
  autoPilot: false,
  events: [],
  pendingRushOrder: null,
  pendingConflict: null,
  focusedLotId: null,
  requestFocusLot: noop,
  clearFocusLot: noop,
  setSpeed: noop,
  setAutoPilot: noop,
  autoReschedule: noop,
  fixManually: noop,
  isUpdatingSpeed: false,
  isResolvingConflict: false,
  clockError: null,
  acquireInteractionPause: noop,
  releaseInteractionPause: noop,
};

export const DemoClockContext = createContext<DemoClockContextValue>(FALLBACK_CLOCK);

/** High-frequency interpolated virtual timestamp (ms), isolated so non-clock consumers do not re-render at 10Hz. */
export const DemoClockTickContext = createContext<number | null>(null);

export function useDemoClock(): DemoClockContextValue {
  return useContext(DemoClockContext);
}

export function useDemoVirtualNowMs(): number | null {
  return useContext(DemoClockTickContext);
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
