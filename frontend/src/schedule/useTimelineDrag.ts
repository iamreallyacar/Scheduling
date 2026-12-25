import { useCallback, useEffect, useRef, useState, type PointerEvent as ReactPointerEvent, type RefObject } from 'react';
import {
  computeAutoScrollDelta,
  estimateGhostEndUtc,
  pointerXToInstantMs,
  snapUtcToPlantQuarterHour,
  type DragItem,
  type TimelineRangeMs,
} from './timelineDrag';

const DRAG_THRESHOLD_PX = 5;

export interface ActiveDragState {
  item: DragItem;
  clientX: number;
  clientY: number;
  targetResourceId: number | null;
  snappedStartUtc: string | null;
  ghostEndUtc: string | null;
}

interface TimelineDrop {
  item: DragItem;
  resourceId: number;
  plannedStart: string;
}

interface UseTimelineDragOptions {
  enabled: boolean;
  timeZone: string;
  range: TimelineRangeMs | null;
  viewportRef: RefObject<HTMLDivElement | null>;
  onDrop: (drop: TimelineDrop) => void;
  onDragStart?: () => void;
}

interface PendingDrag {
  item: DragItem;
  pointerId: number;
  captureEl: HTMLElement;
  startX: number;
  startY: number;
  grabOffsetMs: number;
}

/**
 * Manages pointer-capture drag-and-drop for timeline placement bars and unscheduled lots,
 * including 15-minute plant-local snapping, edge auto-scrolling, and Escape cancellation.
 */
export function useTimelineDrag({ enabled, timeZone, range, viewportRef, onDrop, onDragStart }: UseTimelineDragOptions) {
  const [activeDrag, setActiveDrag] = useState<ActiveDragState | null>(null);
  const pendingRef = useRef<PendingDrag | null>(null);
  const activeRef = useRef<ActiveDragState | null>(null);
  const rafRef = useRef<number | null>(null);
  const suppressClickRef = useRef(false);

  const rangeRef = useRef(range);
  const timeZoneRef = useRef(timeZone);
  const onDropRef = useRef(onDrop);
  const onDragStartRef = useRef(onDragStart);

  useEffect(() => {
    rangeRef.current = range;
    timeZoneRef.current = timeZone;
    onDropRef.current = onDrop;
    onDragStartRef.current = onDragStart;
  });

  const resolveTarget = useCallback(
    (clientX: number, clientY: number, item: DragItem, grabOffsetMs: number): ActiveDragState => {
      const viewport = viewportRef.current;
      const currentRange = rangeRef.current;
      if (viewport === null || currentRange === null) {
        return { item, clientX, clientY, targetResourceId: null, snappedStartUtc: null, ghostEndUtc: null };
      }

      const viewportRect = viewport.getBoundingClientRect();
      const withinHorizontalBounds = viewportRect.width === 0 || (clientX >= viewportRect.left && clientX <= viewportRect.right);
      if (!withinHorizontalBounds) {
        return { item, clientX, clientY, targetResourceId: null, snappedStartUtc: null, ghostEndUtc: null };
      }

      const lanes = viewport.querySelectorAll<HTMLElement>('.timeline-lane[data-resource-id]');
      for (const lane of lanes) {
        const laneRect = lane.getBoundingClientRect();
        if (clientY >= laneRect.top && clientY <= laneRect.bottom) {
          const resourceId = Number(lane.dataset['resourceId']);
          const instantMs = pointerXToInstantMs(clientX, laneRect, currentRange, grabOffsetMs);
          const snappedStartUtc = snapUtcToPlantQuarterHour(instantMs, timeZoneRef.current);
          const ghostEndUtc = estimateGhostEndUtc(snappedStartUtc, item);
          return { item, clientX, clientY, targetResourceId: resourceId, snappedStartUtc, ghostEndUtc };
        }
      }

      return { item, clientX, clientY, targetResourceId: null, snappedStartUtc: null, ghostEndUtc: null };
    },
    [viewportRef],
  );

  const stopAutoScroll = useCallback(() => {
    if (rafRef.current !== null) {
      cancelAnimationFrame(rafRef.current);
      rafRef.current = null;
    }
  }, []);

  const releaseCapture = useCallback((pending: PendingDrag | null) => {
    if (pending === null) {
      return;
    }
    try {
      if (pending.captureEl.hasPointerCapture(pending.pointerId)) {
        pending.captureEl.releasePointerCapture(pending.pointerId);
      }
    } catch {
      // Ignore release errors when the element is no longer connected or synthetic events are used.
    }
  }, []);

  const cleanupRef = useRef<(() => void) | null>(null);

  const cancelDrag = useCallback(() => {
    stopAutoScroll();
    releaseCapture(pendingRef.current);
    pendingRef.current = null;
    activeRef.current = null;
    setActiveDrag(null);
    cleanupRef.current?.();
    cleanupRef.current = null;
  }, [releaseCapture, stopAutoScroll]);

  useEffect(() => {
    return () => {
      stopAutoScroll();
      cleanupRef.current?.();
      cleanupRef.current = null;
    };
  }, [stopAutoScroll]);

  const startAutoScroll = useCallback(() => {
    if (rafRef.current !== null) {
      return;
    }
    const tick = () => {
      const current = activeRef.current;
      const pending = pendingRef.current;
      const viewport = viewportRef.current;
      if (current === null || pending === null) {
        rafRef.current = null;
        return;
      }
      if (viewport !== null) {
        const rect = viewport.getBoundingClientRect();
        // Exclude sticky Machine/Status columns from the left horizontal auto-scroll edge.
        const firstLane = viewport.querySelector<HTMLElement>('.timeline-lane');
        const laneLeft = firstLane !== null ? Math.max(rect.left, firstLane.getBoundingClientRect().left) : rect.left;
        const nearVertical = current.clientY >= rect.top - 24 && current.clientY <= rect.bottom + 24;
        const nearHorizontal = current.clientX >= laneLeft - 24 && current.clientX <= rect.right + 24;
        const dx = nearVertical ? computeAutoScrollDelta(current.clientX, laneLeft, rect.right) : 0;
        const dy = nearHorizontal ? computeAutoScrollDelta(current.clientY, rect.top, rect.bottom) : 0;
        if (dx !== 0 || dy !== 0) {
          const prevLeft = viewport.scrollLeft;
          const prevTop = viewport.scrollTop;
          viewport.scrollLeft += dx;
          viewport.scrollTop += dy;
          if (viewport.scrollLeft !== prevLeft || viewport.scrollTop !== prevTop) {
            const next = resolveTarget(current.clientX, current.clientY, pending.item, pending.grabOffsetMs);
            activeRef.current = next;
            setActiveDrag(next);
          }
        }
      }
      rafRef.current = requestAnimationFrame(tick);
    };
    rafRef.current = requestAnimationFrame(tick);
  }, [resolveTarget, viewportRef]);

  const beginDrag = useCallback(
    (event: ReactPointerEvent<HTMLElement>, item: DragItem, grabOffsetMs = 0) => {
      if (!enabled || event.button !== 0) {
        return;
      }
      cancelDrag();
      const pending: PendingDrag = {
        item,
        pointerId: event.pointerId,
        captureEl: event.currentTarget,
        startX: event.clientX,
        startY: event.clientY,
        grabOffsetMs,
      };
      pendingRef.current = pending;

      const handlePointerMove = (moveEvent: PointerEvent) => {
        if (moveEvent.pointerId !== pending.pointerId) {
          return;
        }
        if (activeRef.current === null) {
          const distance = Math.hypot(moveEvent.clientX - pending.startX, moveEvent.clientY - pending.startY);
          if (distance < DRAG_THRESHOLD_PX) {
            return;
          }
          try {
            pending.captureEl.setPointerCapture(pending.pointerId);
          } catch {
            // Ignore synthetic pointer capture errors in headless/jsdom environments.
          }
          onDragStartRef.current?.();
          startAutoScroll();
        }
        const next = resolveTarget(moveEvent.clientX, moveEvent.clientY, pending.item, pending.grabOffsetMs);
        activeRef.current = next;
        setActiveDrag(next);
      };

      const handlePointerUp = (upEvent: PointerEvent) => {
        if (upEvent.pointerId !== pending.pointerId) {
          return;
        }
        const finished = activeRef.current;
        cancelDrag();
        if (finished === null) {
          return;
        }
        suppressClickRef.current = true;
        setTimeout(() => {
          suppressClickRef.current = false;
        }, 0);

        if (finished.targetResourceId === null || finished.snappedStartUtc === null) {
          return;
        }
        const unchanged =
          finished.item.source === 'placement' &&
          finished.targetResourceId === finished.item.originalResourceId &&
          finished.item.originalPlannedStart !== null &&
          Date.parse(finished.snappedStartUtc) === Date.parse(finished.item.originalPlannedStart);
        if (!unchanged) {
          onDropRef.current({
            item: finished.item,
            resourceId: finished.targetResourceId,
            plannedStart: finished.snappedStartUtc,
          });
        }
      };

      const handlePointerCancel = (cancelEvent: PointerEvent) => {
        if (cancelEvent.pointerId !== pending.pointerId) {
          return;
        }
        cancelDrag();
      };

      const handleKeyDown = (keyEvent: KeyboardEvent) => {
        if (keyEvent.key === 'Escape') {
          keyEvent.preventDefault();
          cancelDrag();
        }
      };

      window.addEventListener('pointermove', handlePointerMove);
      window.addEventListener('pointerup', handlePointerUp);
      window.addEventListener('pointercancel', handlePointerCancel);
      window.addEventListener('keydown', handleKeyDown);
      cleanupRef.current = () => {
        window.removeEventListener('pointermove', handlePointerMove);
        window.removeEventListener('pointerup', handlePointerUp);
        window.removeEventListener('pointercancel', handlePointerCancel);
        window.removeEventListener('keydown', handleKeyDown);
      };
    },
    [cancelDrag, enabled, resolveTarget, startAutoScroll],
  );

  const consumeSuppressClick = useCallback(() => {
    if (suppressClickRef.current) {
      suppressClickRef.current = false;
      return true;
    }
    return false;
  }, []);

  return {
    activeDrag,
    beginDrag,
    cancelDrag,
    consumeSuppressClick,
  };
}
