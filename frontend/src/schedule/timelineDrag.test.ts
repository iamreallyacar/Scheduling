import { describe, expect, it } from 'vitest';
import {
  computeAutoScrollDelta,
  computeEarliestAllowedStartUtc,
  estimateGhostEndUtc,
  pointerXToInstantMs,
  snapUtcToPlantQuarterHour,
  type DragItem,
} from './timelineDrag';

describe('snapUtcToPlantQuarterHour', () => {
  it('snaps to the nearest 15-minute plant-local increment', () => {
    // 08:07 in UTC -> 08:00
    expect(snapUtcToPlantQuarterHour(Date.parse('2026-05-04T08:07:00.000Z'), 'UTC')).toBe('2026-05-04T08:00:00.000Z');
    // 08:08 in UTC -> 08:15
    expect(snapUtcToPlantQuarterHour(Date.parse('2026-05-04T08:08:00.000Z'), 'UTC')).toBe('2026-05-04T08:15:00.000Z');
    // 23:55 in UTC -> next day 00:00
    expect(snapUtcToPlantQuarterHour(Date.parse('2026-05-04T23:55:00.000Z'), 'UTC')).toBe('2026-05-05T00:00:00.000Z');
  });

  it('respects non-UTC plant time zones including half-hour offsets', () => {
    // Asia/Kolkata is UTC+05:30: 02:38Z is 08:08 local -> snaps to 08:15 local -> 02:45Z
    expect(snapUtcToPlantQuarterHour(Date.parse('2026-05-04T02:38:00.000Z'), 'Asia/Kolkata')).toBe('2026-05-04T02:45:00.000Z');
  });

  it('preserves the second occurrence during DST fall-back without jumping an hour backwards', () => {
    // Europe/Berlin falls back on 2026-10-25 at 03:00+02:00 -> 02:00+01:00 (01:00Z).
    // 01:08Z is 02:08+01:00 (second occurrence) -> must snap to 01:15Z (02:15+01:00), not 00:15Z.
    expect(snapUtcToPlantQuarterHour(Date.parse('2026-10-25T01:08:00.000Z'), 'Europe/Berlin')).toBe('2026-10-25T01:15:00.000Z');
    // 00:08Z is 02:08+02:00 (first occurrence) -> snaps to 00:15Z (02:15+02:00).
    expect(snapUtcToPlantQuarterHour(Date.parse('2026-10-25T00:08:00.000Z'), 'Europe/Berlin')).toBe('2026-10-25T00:15:00.000Z');
  });
});

describe('pointerXToInstantMs', () => {
  const range = { startMs: Date.parse('2026-05-04T00:00:00.000Z'), endMs: Date.parse('2026-05-05T00:00:00.000Z') };

  it('maps pointer x linearly across the lane and applies grab offset', () => {
    const lane = { left: 100, width: 480 };
    // Halfway across 24h = 12:00, minus 1h grab offset = 11:00
    const ms = pointerXToInstantMs(340, lane, range, 60 * 60_000);
    expect(new Date(ms).toISOString()).toBe('2026-05-04T11:00:00.000Z');
  });

  it('clamps to the visible timeline range', () => {
    const lane = { left: 100, width: 480 };
    expect(pointerXToInstantMs(0, lane, range, 0)).toBe(range.startMs);
    expect(pointerXToInstantMs(9999, lane, range, 0)).toBe(range.endMs - 60_000);
  });
});

describe('computeAutoScrollDelta', () => {
  it('returns 0 in the middle and negative/positive deltas near the edges', () => {
    expect(computeAutoScrollDelta(500, 100, 900, 48, 16)).toBe(0);
    expect(computeAutoScrollDelta(110, 100, 900, 48, 16)).toBeLessThan(0);
    expect(computeAutoScrollDelta(890, 100, 900, 48, 16)).toBeGreaterThan(0);
  });
});

describe('estimateGhostEndUtc', () => {
  it('uses original span for existing placements and durationMinutes for unscheduled lots', () => {
    const placementItem: DragItem = {
      source: 'placement',
      lotId: 1,
      placementId: 10,
      label: 'ORD-1/L1',
      durationMinutes: 60,
      resourceTypeId: 1,
      earliestAllowedStartUtc: null,
      originalResourceId: 2,
      originalPlannedStart: '2026-05-04T08:00:00.000Z',
      originalPlannedEnd: '2026-05-04T10:30:00.000Z',
    };
    expect(estimateGhostEndUtc('2026-05-04T09:00:00.000Z', placementItem)).toBe('2026-05-04T11:30:00.000Z');

    const unscheduledItem: DragItem = {
      source: 'unscheduled',
      lotId: 2,
      placementId: null,
      label: 'ORD-2/L1',
      durationMinutes: 90,
      resourceTypeId: 1,
      earliestAllowedStartUtc: null,
      originalResourceId: null,
      originalPlannedStart: null,
      originalPlannedEnd: null,
    };
    expect(estimateGhostEndUtc('2026-05-04T09:00:00.000Z', unscheduledItem)).toBe('2026-05-04T10:30:00.000Z');
  });
});

describe('computeEarliestAllowedStartUtc', () => {
  it('computes max(predecessor.plannedEnd + minLagMinutes) across placed predecessors of the same order', () => {
    const placements = [
      { orderId: 1, sequenceNo: 1, plannedEnd: '2026-05-04T08:00:00.000Z' },
      { orderId: 1, sequenceNo: 2, plannedEnd: '2026-05-04T09:30:00.000Z' },
      { orderId: 2, sequenceNo: 1, plannedEnd: '2026-05-04T15:00:00.000Z' },
    ];
    expect(
      computeEarliestAllowedStartUtc(
        1,
        [
          { sequenceNo: 1, minLagMinutes: 120 },
          { sequenceNo: 2, minLagMinutes: 15 },
        ],
        placements,
      ),
    ).toBe('2026-05-04T10:00:00.000Z');
    expect(computeEarliestAllowedStartUtc(1, [], placements)).toBeNull();
  });
});
