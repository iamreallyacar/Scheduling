import { utcToPlantLocal } from '../calendar/plantClock';

const SNAP_MINUTES = 15;
const MINUTE_MS = 60_000;
const SNAP_MS = SNAP_MINUTES * MINUTE_MS;

export interface TimelineRangeMs {
  startMs: number;
  endMs: number;
}

export interface DragItem {
  source: 'placement' | 'unscheduled';
  lotId: number;
  placementId: number | null;
  label: string;
  durationMinutes: number;
  resourceTypeId: number;
  earliestAllowedStartUtc: string | null;
  originalResourceId: number | null;
  originalPlannedStart: string | null;
  originalPlannedEnd: string | null;
}

/**
 * Computes the R4 earliest-allowed-start UTC ISO string for an unscheduled lot from its
 * predecessors and the currently loaded timeline placements.
 */
export function computeEarliestAllowedStartUtc(
  orderId: number,
  predecessors: readonly { sequenceNo: number; minLagMinutes: number }[],
  placements: readonly { orderId: number; sequenceNo: number; plannedEnd: string }[],
): string | null {
  if (predecessors.length === 0) {
    return null;
  }
  let maxMs: number | null = null;
  for (const pred of predecessors) {
    for (const placement of placements) {
      if (placement.orderId === orderId && placement.sequenceNo === pred.sequenceNo) {
        const candidateMs = Date.parse(placement.plannedEnd) + pred.minLagMinutes * MINUTE_MS;
        if (maxMs === null || candidateMs > maxMs) {
          maxMs = candidateMs;
        }
      }
    }
  }
  return maxMs === null ? null : new Date(maxMs).toISOString();
}

/**
 * Snaps a UTC instant (in epoch ms) to the nearest 15-minute plant-local wall-clock increment
 * and returns the corresponding UTC ISO string.
 */
export function snapUtcToPlantQuarterHour(instantMs: number, timeZone: string): string {
  const truncatedMinuteMs = Math.floor(instantMs / MINUTE_MS) * MINUTE_MS;
  const localText = utcToPlantLocal(new Date(truncatedMinuteMs).toISOString(), timeZone);
  // Compute the plant UTC offset at this exact instant so DST fall-back preserves occurrence.
  const localMinuteMs = Date.parse(`${localText}:00Z`);
  const offsetMs = localMinuteMs - truncatedMinuteMs;
  const snappedLocalMs = Math.round((instantMs + offsetMs) / SNAP_MS) * SNAP_MS;
  return new Date(snappedLocalMs - offsetMs).toISOString();
}

/**
 * Maps a pointer's clientX position inside a timeline lane to a UTC epoch ms instant,
 * accounting for where on the bar the user grabbed it, clamped to the shown range.
 */
export function pointerXToInstantMs(
  clientX: number,
  laneRect: { left: number; width: number },
  range: TimelineRangeMs,
  grabOffsetMs: number,
): number {
  if (laneRect.width <= 0) {
    return range.startMs;
  }
  const share = (clientX - laneRect.left) / laneRect.width;
  const rawMs = range.startMs + share * (range.endMs - range.startMs) - grabOffsetMs;
  return Math.max(range.startMs, Math.min(rawMs, range.endMs - MINUTE_MS));
}

/**
 * Computes a smooth auto-scroll step (in pixels per frame) when the pointer is within
 * `edgePx` of either end of a scrollable viewport axis.
 */
export function computeAutoScrollDelta(
  pointerPos: number,
  viewportStart: number,
  viewportEnd: number,
  edgePx = 48,
  maxStepPx = 16,
): number {
  if (viewportEnd <= viewportStart || edgePx <= 0) {
    return 0;
  }
  const distFromStart = pointerPos - viewportStart;
  if (distFromStart < edgePx) {
    const ratio = Math.min(1, Math.max(0, (edgePx - distFromStart) / edgePx));
    return -Math.ceil(ratio * maxStepPx);
  }
  const distFromEnd = viewportEnd - pointerPos;
  if (distFromEnd < edgePx) {
    const ratio = Math.min(1, Math.max(0, (edgePx - distFromEnd) / edgePx));
    return Math.ceil(ratio * maxStepPx);
  }
  return 0;
}

/**
 * Estimates a visual end time for the drag ghost bar while dragging (before server preview in v3 Slice 4).
 */
export function estimateGhostEndUtc(snappedStartUtc: string, item: DragItem): string {
  const startMs = Date.parse(snappedStartUtc);
  if (item.originalPlannedStart !== null && item.originalPlannedEnd !== null) {
    const originalSpanMs = Date.parse(item.originalPlannedEnd) - Date.parse(item.originalPlannedStart);
    if (originalSpanMs > 0) {
      return new Date(startMs + originalSpanMs).toISOString();
    }
  }
  return new Date(startMs + Math.max(15, item.durationMinutes) * MINUTE_MS).toISOString();
}
