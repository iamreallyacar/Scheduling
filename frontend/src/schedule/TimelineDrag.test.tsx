import { fireEvent, screen, waitFor } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import type { TimelineResponse, UnscheduledLotResponse } from '../api/generated';
import { plannerUser, sentBody, stubApi, viewerUser } from '../testing/fakeApi';
import { renderApp } from '../testing/renderApp';

const building = { id: 1, name: 'Building machine' };

const timelineSample: TimelineResponse = {
  start: '2026-05-04T00:00:00Z',
  end: '2026-05-05T00:00:00Z',
  resourceTypes: [
    {
      id: 1,
      name: 'Building machine',
      resources: [
        {
          id: 10,
          name: 'Builder 1',
          isActive: true,
          status: 'Idle',
          workingPeriods: [{ start: '2026-05-04T00:00:00Z', end: '2026-05-05T00:00:00Z' }],
          unavailabilities: [],
          placements: [
            {
              placementId: 101,
              plannedStart: '2026-05-04T06:00:00Z',
              plannedEnd: '2026-05-04T08:00:00Z',
              lotId: 501,
              lotNo: 1,
              quantity: 100,
              durationMinutes: 120,
              status: 'Scheduled',
              actions: { canChangePlacement: true, canRecordProgress: true },
              orderId: 1,
              orderNo: 'SO-1001',
              product: { id: 1, code: 'T-1', name: 'Tire 1' },
              orderIsLate: false,
              sequenceNo: 1,
              resourceType: building,
            },
            {
              placementId: 102,
              plannedStart: '2026-05-04T10:00:00Z',
              plannedEnd: '2026-05-04T12:00:00Z',
              lotId: 502,
              lotNo: 2,
              quantity: 100,
              durationMinutes: 120,
              status: 'InProgress',
              actions: { canChangePlacement: false, canRecordProgress: true },
              orderId: 1,
              orderNo: 'SO-1001',
              product: { id: 1, code: 'T-1', name: 'Tire 1' },
              orderIsLate: false,
              sequenceNo: 1,
              resourceType: building,
            },
          ],
        },
        {
          id: 11,
          name: 'Builder 2',
          isActive: true,
          status: 'Idle',
          workingPeriods: [{ start: '2026-05-04T00:00:00Z', end: '2026-05-05T00:00:00Z' }],
          unavailabilities: [],
          placements: [],
        },
      ],
    },
  ],
};

const unscheduledLot: UnscheduledLotResponse = {
  id: 601,
  lotNo: 1,
  quantity: 80,
  durationMinutes: 90,
  orderId: 2,
  orderNo: 'SO-2001',
  dueDate: '2026-05-10',
  sequenceNo: 1,
  resourceType: building,
  predecessors: [],
};

function stubTimelineGeometry() {
  const viewport = document.querySelector<HTMLElement>('.timeline-viewport');
  if (viewport === null) {
    throw new Error('Expected .timeline-viewport to be mounted.');
  }
  viewport.getBoundingClientRect = () => ({ left: 0, top: 0, right: 960, bottom: 300, width: 960, height: 300, x: 0, y: 0, toJSON: () => ({}) });
  const lane1 = document.querySelector<HTMLElement>('.timeline-lane[data-resource-id="10"]');
  if (lane1 !== null) {
    lane1.getBoundingClientRect = () => ({ left: 0, top: 50, right: 960, bottom: 90, width: 960, height: 40, x: 0, y: 50, toJSON: () => ({}) });
  }
  const lane2 = document.querySelector<HTMLElement>('.timeline-lane[data-resource-id="11"]');
  if (lane2 !== null) {
    lane2.getBoundingClientRect = () => ({ left: 0, top: 90, right: 960, bottom: 130, width: 960, height: 40, x: 0, y: 90, toJSON: () => ({}) });
  }
  return { viewport };
}

describe('Timeline drag-and-drop', () => {
  it('drags an unstarted placement bar horizontally and vertically to another machine and snaps to 15-minute increments', async () => {
    const requests = stubApi({
      'GET /api/v1/me': () => ({ status: 200, body: plannerUser }),
      'GET /api/v1/versions': () => ({
        status: 200,
        body: [{ id: 1, name: 'Live', isLive: true, actions: { canRename: false, canDelete: false, canPublish: false } }],
      }),
      'GET /api/v1/versions/live/timeline': () => ({ status: 200, body: timelineSample }),
      'GET /api/v1/versions/live/conflicts': () => ({ status: 200, body: [] }),
      'GET /api/v1/versions/live/unscheduled-lots': () => ({ status: 200, body: [unscheduledLot] }),
      'PUT /api/v1/versions/live/lots/501/placement': () => ({
        status: 200,
        body: {
          placementId: 101,
          lotId: 501,
          resource: { id: 11, name: 'Builder 2' },
          plannedStart: '2026-05-04T12:15:00Z',
          plannedEnd: '2026-05-04T14:15:00Z',
        },
      }),
    });

    renderApp('/schedule?from=2026-05-04&zoom=day');
    const bar = await screen.findByRole('button', { name: 'SO-1001/L1' });
    expect(bar).toHaveAttribute('data-draggable', 'true');
    const startedBar = screen.getByRole('button', { name: 'SO-1001/L2' });
    expect(startedBar).toHaveAttribute('data-draggable', 'false');

    stubTimelineGeometry();

    // 24h across 960px = 40px per hour. Bar starts at 06:00 (240px). Grab at 240px (0 offset).
    // Move to x=489 (12.225h = 12:13.5 -> snaps to 12:15) on lane 2 (y=110).
    fireEvent.pointerDown(bar, { pointerId: 1, button: 0, clientX: 240, clientY: 70 });
    fireEvent.pointerMove(window, { pointerId: 1, clientX: 489, clientY: 110 });
    expect(document.querySelector('.timeline-bar-ghost')).not.toBeNull();
    fireEvent.pointerUp(window, { pointerId: 1, clientX: 489, clientY: 110 });

    await waitFor(() => {
      expect(sentBody(requests, 'PUT', '/api/v1/versions/live/lots/501/placement')).toEqual({
        resourceId: 11,
        plannedStart: '2026-05-04T12:15:00.000Z',
      });
    });
  });

  it('drags an unscheduled lot onto a machine row in a scenario version', async () => {
    const requests = stubApi({
      'GET /api/v1/me': () => ({ status: 200, body: plannerUser }),
      'GET /api/v1/versions': () => ({
        status: 200,
        body: [
          { id: 1, name: 'Live', isLive: true, actions: { canRename: false, canDelete: false, canPublish: false } },
          { id: 7, name: 'What-if', isLive: false, actions: { canRename: true, canDelete: true, canPublish: true } },
        ],
      }),
      'GET /api/v1/versions/7/timeline': () => ({ status: 200, body: timelineSample }),
      'GET /api/v1/versions/7/conflicts': () => ({ status: 200, body: [] }),
      'GET /api/v1/versions/7/unscheduled-lots': () => ({ status: 200, body: [unscheduledLot] }),
      'PUT /api/v1/versions/7/lots/601/placement': () => ({
        status: 200,
        body: {
          placementId: 201,
          lotId: 601,
          resource: { id: 11, name: 'Builder 2' },
          plannedStart: '2026-05-04T08:00:00Z',
          plannedEnd: '2026-05-04T09:30:00Z',
        },
      }),
    });

    renderApp('/schedule?from=2026-05-04&zoom=day&version=7');
    const rowCell = await screen.findByText('SO-2001');
    const row = rowCell.closest('tr');
    if (row === null) {
      throw new Error('Expected unscheduled lot row.');
    }
    expect(row).toHaveAttribute('data-draggable', 'true');

    stubTimelineGeometry();

    // Drag from unscheduled row onto Builder 2 at x=320 (08:00).
    fireEvent.pointerDown(row, { pointerId: 2, button: 0, clientX: 50, clientY: 400 });
    fireEvent.pointerMove(window, { pointerId: 2, clientX: 320, clientY: 110 });
    fireEvent.pointerUp(window, { pointerId: 2, clientX: 320, clientY: 110 });

    await waitFor(() => {
      expect(sentBody(requests, 'PUT', '/api/v1/versions/7/lots/601/placement')).toEqual({
        resourceId: 11,
        plannedStart: '2026-05-04T08:00:00.000Z',
      });
    });
  });

  it('cancels drag cleanly on Escape without calling the placement endpoint', async () => {
    const requests = stubApi({
      'GET /api/v1/me': () => ({ status: 200, body: plannerUser }),
      'GET /api/v1/versions': () => ({
        status: 200,
        body: [{ id: 1, name: 'Live', isLive: true, actions: { canRename: false, canDelete: false, canPublish: false } }],
      }),
      'GET /api/v1/versions/live/timeline': () => ({ status: 200, body: timelineSample }),
      'GET /api/v1/versions/live/conflicts': () => ({ status: 200, body: [] }),
      'GET /api/v1/versions/live/unscheduled-lots': () => ({ status: 200, body: [] }),
    });

    renderApp('/schedule?from=2026-05-04&zoom=day');
    const bar = await screen.findByRole('button', { name: 'SO-1001/L1' });
    stubTimelineGeometry();

    fireEvent.pointerDown(bar, { pointerId: 3, button: 0, clientX: 240, clientY: 70 });
    fireEvent.pointerMove(window, { pointerId: 3, clientX: 480, clientY: 110 });
    expect(document.querySelector('.timeline-bar-ghost')).not.toBeNull();

    fireEvent.keyDown(window, { key: 'Escape' });
    expect(document.querySelector('.timeline-bar-ghost')).toBeNull();

    fireEvent.pointerUp(window, { pointerId: 3, clientX: 480, clientY: 110 });
    expect(requests.filter((call) => call.method === 'PUT')).toHaveLength(0);
  });

  it('surfaces structured 422 violations on rejected drop without resetting timeline scroll position', async () => {
    stubApi({
      'GET /api/v1/me': () => ({ status: 200, body: plannerUser }),
      'GET /api/v1/versions': () => ({
        status: 200,
        body: [{ id: 1, name: 'Live', isLive: true, actions: { canRename: false, canDelete: false, canPublish: false } }],
      }),
      'GET /api/v1/versions/live/timeline': () => ({ status: 200, body: timelineSample }),
      'GET /api/v1/versions/live/conflicts': () => ({ status: 200, body: [] }),
      'GET /api/v1/versions/live/unscheduled-lots': () => ({ status: 200, body: [] }),
      'PUT /api/v1/versions/live/lots/501/placement': () => ({
        status: 422,
        body: {
          status: 422,
          code: 'rule.violation',
          detail: 'Placement violates scheduling rules.',
          violations: [
            {
              rule: 'R4',
              code: 'rule.R4.dependency',
              conflict: { type: 'placement', id: 102 },
              detail: 'Starts before predecessor finishes plus lag.',
              earliestAllowedStart: '2026-05-04T14:00:00Z',
            },
          ],
        },
      }),
    });

    renderApp('/schedule?from=2026-05-04&zoom=day');
    const bar = await screen.findByRole('button', { name: 'SO-1001/L1' });
    const { viewport } = stubTimelineGeometry();
    viewport.scrollLeft = 180;
    viewport.scrollTop = 25;

    fireEvent.pointerDown(bar, { pointerId: 4, button: 0, clientX: 240, clientY: 70 });
    fireEvent.pointerMove(window, { pointerId: 4, clientX: 480, clientY: 110 });
    fireEvent.pointerUp(window, { pointerId: 4, clientX: 480, clientY: 110 });

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Could not place SO-1001/L1');
    expect(alert).toHaveTextContent('Starts before predecessor finishes plus lag.');
    expect(alert).toHaveTextContent('Earliest allowed start:');
    expect(alert).toHaveTextContent('rule.R4.dependency');

    expect(viewport.scrollLeft).toBe(180);
    expect(viewport.scrollTop).toBe(25);
  });

  it('keeps placement bars and unscheduled lots non-draggable for Viewers', async () => {
    stubApi({
      'GET /api/v1/me': () => ({ status: 200, body: viewerUser }),
      'GET /api/v1/versions': () => ({
        status: 200,
        body: [{ id: 1, name: 'Live', isLive: true, actions: { canRename: false, canDelete: false, canPublish: false } }],
      }),
      'GET /api/v1/versions/live/timeline': () => ({ status: 200, body: timelineSample }),
      'GET /api/v1/versions/live/conflicts': () => ({ status: 200, body: [] }),
      'GET /api/v1/versions/live/unscheduled-lots': () => ({ status: 200, body: [unscheduledLot] }),
    });

    renderApp('/schedule?from=2026-05-04&zoom=day');
    const bar = await screen.findByRole('button', { name: 'SO-1001/L1' });
    expect(bar).toHaveAttribute('data-draggable', 'false');
    const row = (await screen.findByText('SO-2001')).closest('tr');
    expect(row).toHaveAttribute('data-draggable', 'false');
  });

  it('shows R1 row eligibility, R4 boundary line, and live debounced preview feedback during drag', async () => {
    const curing = { id: 2, name: 'Curing press' };
    const timelineWithTypes: TimelineResponse = {
      ...timelineSample,
      resourceTypes: [
        ...timelineSample.resourceTypes,
        {
          id: 2,
          name: 'Curing press',
          resources: [
            {
              id: 20,
              name: 'Press 1',
              isActive: true,
              status: 'Idle',
              workingPeriods: [{ start: '2026-05-04T00:00:00Z', end: '2026-05-05T00:00:00Z' }],
              unavailabilities: [],
              placements: [],
            },
          ],
        },
      ],
    };
    const dependentLot: UnscheduledLotResponse = {
      ...unscheduledLot,
      id: 602,
      orderId: 1,
      orderNo: 'SO-1001',
      sequenceNo: 2,
      resourceType: curing,
      predecessors: [{ sequenceNo: 1, resourceType: building, minLagMinutes: 60 }],
    };

    stubApi({
      'GET /api/v1/me': () => ({ status: 200, body: plannerUser }),
      'GET /api/v1/versions': () => ({
        status: 200,
        body: [{ id: 1, name: 'Live', isLive: true, actions: { canRename: false, canDelete: false, canPublish: false } }],
      }),
      'GET /api/v1/versions/live/timeline': () => ({ status: 200, body: timelineWithTypes }),
      'GET /api/v1/versions/live/conflicts': () => ({ status: 200, body: [] }),
      'GET /api/v1/versions/live/unscheduled-lots': () => ({ status: 200, body: [dependentLot] }),
      'POST /api/v1/versions/live/lots/602/placement/preview': (request) => {
        const body = request.body as { resourceId: number; plannedStart: string };
        if (body.resourceId === 10) {
          return {
            status: 200,
            body: {
              lotId: 602,
              resourceId: 10,
              plannedStart: body.plannedStart.replace('.000Z', '+00:00'),
              plannedEnd: '2026-05-04T13:30:00+00:00',
              isValid: false,
              violations: [
                {
                  rule: 'R1',
                  code: 'rule.R1.resource_type',
                  conflict: { type: 'resource', id: 10 },
                  detail: "This machine is not of the type the lot's stage needs.",
                  earliestAllowedStart: null,
                },
              ],
            },
          };
        }
        return {
          status: 200,
          body: {
            lotId: 602,
            resourceId: 20,
            plannedStart: body.plannedStart.replace('.000Z', '+00:00'),
            plannedEnd: '2026-05-04T15:30:00+00:00',
            isValid: true,
            violations: [],
          },
        };
      },
    });

    renderApp('/schedule?from=2026-05-04&zoom=day');
    const queueRow = (await screen.findByText('SO-1001')).closest('tr');
    if (queueRow === null) {
      throw new Error('Expected unscheduled lot row.');
    }
    stubTimelineGeometry();
    const pressLane = document.querySelector<HTMLElement>('.timeline-lane[data-resource-id="20"]');
    if (pressLane !== null) {
      pressLane.getBoundingClientRect = () => ({ left: 0, top: 140, right: 960, bottom: 180, width: 960, height: 40, x: 0, y: 140, toJSON: () => ({}) });
    }

    // Start dragging curing lot over ineligible Builder 1 row (resource 10).
    fireEvent.pointerDown(queueRow, { pointerId: 9, button: 0, clientX: 50, clientY: 220 });
    fireEvent.pointerMove(window, { pointerId: 9, clientX: 480, clientY: 70 });

    // Instant client-side spatial guides: R1 row eligibility and R4 boundary line.
    const builderRow = document.querySelector<HTMLElement>('.timeline-lane[data-resource-id="10"]')?.closest('tr');
    const pressRow = document.querySelector<HTMLElement>('.timeline-lane[data-resource-id="20"]')?.closest('tr');
    expect(builderRow).toHaveAttribute('data-drag-eligible', 'false');
    expect(pressRow).toHaveAttribute('data-drag-eligible', 'true');
    expect(screen.getByRole('separator', { name: 'Earliest allowed start (R4)' })).toBeInTheDocument();

    // Debounced live preview returns R1 invalid feedback before drop.
    await waitFor(() => {
      const ghost = document.querySelector<HTMLElement>('.timeline-bar-ghost');
      expect(ghost).toHaveAttribute('data-preview-status', 'invalid');
    });
    expect(screen.getByRole('status')).toHaveTextContent('R1:');

    // Move to eligible Press 1 row (resource 20) -> live preview turns valid.
    fireEvent.pointerMove(window, { pointerId: 9, clientX: 560, clientY: 160 });
    await waitFor(() => {
      const ghost = document.querySelector<HTMLElement>('.timeline-bar-ghost');
      expect(ghost).toHaveAttribute('data-preview-status', 'valid');
    });
    expect(screen.getByRole('status')).toHaveTextContent('Valid slot');

    // Escape cancels drag cleanly.
    fireEvent.keyDown(window, { key: 'Escape' });
    expect(document.querySelector('.timeline-bar-ghost')).toBeNull();
  });
});
