import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ConflictedPlacementResponse, ResourceViewResponse, UnscheduledLotResponse } from '../api/generated';
import { type FakeApiAnswer, type FakeApiRequest, plannerUser, problem, sentBody, stubApi, viewerUser } from '../testing/fakeApi';
import { renderApp } from '../testing/renderApp';

const UNSCHEDULED_LOTS_PATH = '/api/v1/versions/live/unscheduled-lots';
const CONFLICTS_PATH = '/api/v1/versions/live/conflicts';
const building = { id: 1, name: 'Building machine' };
const curing = { id: 2, name: 'Curing press' };

// Listed later due date first: the page must keep the order of the answer, not sort it.
const curingLot: UnscheduledLotResponse = {
  id: 52,
  lotNo: 1,
  quantity: 200,
  durationMinutes: 1230,
  orderId: 7,
  orderNo: 'SO-1063',
  dueDate: '2026-11-20',
  sequenceNo: 2,
  resourceType: curing,
  predecessors: [{ sequenceNo: 1, resourceType: building, minLagMinutes: 120 }],
};
const buildingLot: UnscheduledLotResponse = {
  id: 61,
  lotNo: 1,
  quantity: 120,
  durationMinutes: 400,
  orderId: 8,
  orderNo: 'SO-1064',
  dueDate: '2026-11-18',
  sequenceNo: 1,
  resourceType: building,
  predecessors: [],
};

// Listed later start first: the page must keep the order of the answer, not sort it.
const brokenDownPlacement: ConflictedPlacementResponse = {
  placementId: 90,
  plannedStart: '2026-11-17T05:00:00Z',
  plannedEnd: '2026-11-17T09:00:00Z',
  resource: { id: 6, name: 'Press 1' },
  lotId: 42,
  lotNo: 3,
  quantity: 200,
  durationMinutes: 240,
  status: 'Scheduled',
  actions: { canChangePlacement: true, canRecordProgress: true },
  orderId: 9,
  orderNo: 'SO-1042',
  sequenceNo: 2,
  resourceType: curing,
  violations: [
    { rule: 'R3', code: 'rule.R3.unavailable', conflict: { type: 'unavailability', id: 3 }, detail: 'The lot would overlap an unavailability of this machine.', earliestAllowedStart: null },
    { rule: 'R1', code: 'rule.R1.inactive', conflict: { type: 'resource', id: 6 }, detail: 'This machine is inactive.', earliestAllowedStart: null },
  ],
};
const outsideShiftPlacement: ConflictedPlacementResponse = {
  ...brokenDownPlacement,
  placementId: 91,
  plannedStart: '2026-11-16T05:00:00Z',
  plannedEnd: '2026-11-16T09:00:00Z',
  lotId: 43,
  lotNo: 1,
  orderId: 10,
  orderNo: 'SO-1047',
  violations: [{ rule: 'R6', code: 'rule.R6.outside_working_time', conflict: { type: 'resource', id: 6 }, detail: "The start is outside the machine's working time.", earliestAllowedStart: null }],
};

function stubScheduleApi(unscheduledLots: UnscheduledLotResponse[], conflictedPlacements: ConflictedPlacementResponse[] = []) {
  return stubApi({
    'GET /api/v1/me': () => ({ status: 200, body: viewerUser }),
    [`GET ${UNSCHEDULED_LOTS_PATH}`]: () => ({ status: 200, body: unscheduledLots }),
    [`GET ${CONFLICTS_PATH}`]: () => ({ status: 200, body: conflictedPlacements }),
  });
}

describe('schedule page', () => {
  it('AC_175 lists the unscheduled lots of the live version in the order the API returns', async () => {
    stubScheduleApi([curingLot, buildingLot]);
    renderApp('/schedule');

    const queue = await screen.findByRole('table', { name: 'Unscheduled lots (2)' });
    expect(screen.getByText('Version: Live')).toBeInTheDocument();
    const rows = within(queue).getAllByRole('row').slice(1);
    expect(rows.map((row) => within(row).getAllByRole('cell').map((cell) => cell.textContent))).toEqual([
      ['SO-1063', '2 Curing press', '1', '200', '1230', '2026-11-20', '1 Building machine, lag 120 minutes'],
      ['SO-1064', '1 Building machine', '1', '120', '400', '2026-11-18', '-'],
    ]);
    expect(within(queue).getByRole('link', { name: 'SO-1063' })).toHaveAttribute('href', '/orders/7');
  });

  it('AC_175 says that every lot is placed when none waits', async () => {
    stubScheduleApi([]);
    renderApp('/schedule');

    expect(await screen.findByText('Every lot is placed.')).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Unscheduled lots (0)' })).toBeInTheDocument();
  });

  it('AC_184 lists the conflicted placements in the order the API returns, on the plant clock, with every broken rule', async () => {
    stubScheduleApi([], [brokenDownPlacement, outsideShiftPlacement]);
    renderApp('/schedule');

    const conflicts = await screen.findByRole('table', { name: 'Conflicted placements (2)' });
    const rows = within(conflicts).getAllByRole('row').slice(1);
    expect(rows.map((row) => within(row).getAllByRole('cell').map((cell) => cell.textContent))).toEqual([
      [
        'SO-1042',
        '2 Curing press',
        '3',
        'Press 1',
        '17 Nov 2026, 06:00',
        '17 Nov 2026, 10:00',
        'The lot would overlap an unavailability of this machine. rule.R3.unavailableThis machine is inactive. rule.R1.inactive',
      ],
      ['SO-1047', '2 Curing press', '1', 'Press 1', '16 Nov 2026, 06:00', '16 Nov 2026, 10:00', "The start is outside the machine's working time. rule.R6.outside_working_time"],
    ]);
    expect(within(conflicts).getByRole('link', { name: 'SO-1042' })).toHaveAttribute('href', '/orders/9');
    expect(screen.getByText('Times in Europe/Berlin.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Move...' })).not.toBeInTheDocument();
  });

  it('AC_184 says that no placement breaks a rule when none is listed', async () => {
    stubScheduleApi([curingLot]);
    renderApp('/schedule');

    expect(await screen.findByText('No placement breaks a rule.')).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Conflicted placements (0)' })).toBeInTheDocument();
  });

  it('AC_184 a Planner moves a conflicted placement through the placement form filled in with it', async () => {
    stubApi({
      'GET /api/v1/me': () => ({ status: 200, body: plannerUser }),
      [`GET ${UNSCHEDULED_LOTS_PATH}`]: () => ({ status: 200, body: [] }),
      [`GET ${CONFLICTS_PATH}`]: () => ({ status: 200, body: [brokenDownPlacement] }),
      'GET /api/v1/resources': () => ({ status: 200, body: [press1, press2] }),
    });
    const user = userEvent.setup();
    renderApp('/schedule');

    const conflicts = await screen.findByRole('table', { name: 'Conflicted placements (1)' });
    await user.click(within(conflicts).getByRole('button', { name: 'Move...' }));

    const form = await screen.findByRole('form', { name: 'Move lot - Order SO-1042, stage 2 Curing press, lot 3' });
    expect(await within(form).findByLabelText('Machine')).toHaveValue(String(press1.id));
    expect(within(form).getByLabelText('Start')).toHaveValue('2026-11-17T06:00');
    expect(within(form).getByRole('button', { name: 'Remove placement' })).toBeInTheDocument();
  });

  it('AC_213 a conflicted placement of a started lot offers a Planner no move and says why', async () => {
    stubApi({
      'GET /api/v1/me': () => ({ status: 200, body: plannerUser }),
      [`GET ${UNSCHEDULED_LOTS_PATH}`]: () => ({ status: 200, body: [] }),
      [`GET ${CONFLICTS_PATH}`]: () => ({ status: 200, body: [{ ...brokenDownPlacement, status: 'InProgress', actions: { canChangePlacement: false, canRecordProgress: true } }, outsideShiftPlacement] }),
    });
    renderApp('/schedule');

    const conflicts = await screen.findByRole('table', { name: 'Conflicted placements (2)' });
    const startedRow = within(conflicts).getByRole('row', { name: /SO-1042/ });
    expect(within(startedRow).getByText('Started, so it stays on its machine.')).toBeInTheDocument();
    expect(within(startedRow).queryByRole('button', { name: 'Move...' })).not.toBeInTheDocument();
    expect(within(within(conflicts).getByRole('row', { name: /SO-1047/ })).getByRole('button', { name: 'Move...' })).toBeInTheDocument();
  });

  it('AC_237 a conflicted placement offers Move only when the answer allows it, whatever the status says', async () => {
    stubApi({
      'GET /api/v1/me': () => ({ status: 200, body: plannerUser }),
      [`GET ${UNSCHEDULED_LOTS_PATH}`]: () => ({ status: 200, body: [] }),
      [`GET ${CONFLICTS_PATH}`]: () => ({
        status: 200,
        body: [{ ...brokenDownPlacement, actions: { canChangePlacement: false, canRecordProgress: true } }, outsideShiftPlacement],
      }),
    });
    renderApp('/schedule');

    const conflicts = await screen.findByRole('table', { name: 'Conflicted placements (2)' });
    expect(within(within(conflicts).getByRole('row', { name: /SO-1042/ })).queryByRole('button', { name: 'Move...' })).not.toBeInTheDocument();
    expect(within(within(conflicts).getByRole('row', { name: /SO-1047/ })).getByRole('button', { name: 'Move...' })).toBeInTheDocument();
  });

  it('AC_180 a Viewer sees no place action', async () => {
    stubScheduleApi([curingLot]);
    renderApp('/schedule');

    expect(await screen.findByRole('table', { name: 'Unscheduled lots (1)' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Place...' })).not.toBeInTheDocument();
  });

  it('AC_180 a Planner places a queued lot on an active machine of its type, typed on the plant clock and sent in UTC', async () => {
    let queue = [curingLot, buildingLot];
    const requests = stubPlannerApi(
      () => queue,
      () => {
        queue = [buildingLot];
        return { status: 200, body: { lotId: curingLot.id, resourceId: press2.id, plannedStart: '2026-11-16T07:00:00Z', plannedEnd: '2026-11-17T03:30:00Z' } };
      },
    );
    const user = userEvent.setup();
    renderApp('/schedule');

    const queueTable = await screen.findByRole('table', { name: 'Unscheduled lots (2)' });
    await user.click(within(within(queueTable).getByRole('row', { name: /SO-1063/ })).getByRole('button', { name: 'Place...' }));
    const form = await screen.findByRole('form', { name: 'Place lot - Order SO-1063, stage 2 Curing press, lot 1' });
    expect(within(form).getByText('Quantity 200, duration 1230 minutes of working time. Times in Europe/Berlin.')).toBeInTheDocument();
    const machine = await within(form).findByLabelText('Machine');
    expect(within(machine).getAllByRole('option').map((option) => option.textContent)).toEqual(['Choose a machine', 'Press 2']);
    expect(within(form).getByText('Planned end: Calculated when saved')).toBeInTheDocument();
    expect(within(form).queryByRole('button', { name: 'Remove placement' })).not.toBeInTheDocument();
    await user.selectOptions(machine, 'Press 2');
    await user.type(within(form).getByLabelText('Start'), '2026-11-16T08:00');
    await user.click(within(form).getByRole('button', { name: 'Save placement' }));

    expect(await screen.findByRole('table', { name: 'Unscheduled lots (1)' })).toBeInTheDocument();
    expect(screen.queryByRole('form')).not.toBeInTheDocument();
    const machineRequest = requests.find((request) => request.path === '/api/v1/resources');
    expect([machineRequest?.query.get('resourceTypeId'), machineRequest?.query.get('isActive')]).toEqual(['2', 'true']);
    expect(sentBody(requests, 'PUT', `/api/v1/versions/live/lots/${String(curingLot.id)}/placement`)).toEqual({ resourceId: press2.id, plannedStart: '2026-11-16T07:00:00.000Z' });
  });

  it('AC_230 saving a placement with the start untouched sends the stored start, also in the second occurrence of the repeated autumn hour', async () => {
    const autumnPlacement = { ...brokenDownPlacement, plannedStart: '2026-10-25T01:30:00Z', plannedEnd: '2026-10-25T05:30:00Z' };
    const requests = stubApi({
      'GET /api/v1/me': () => ({ status: 200, body: plannerUser }),
      [`GET ${UNSCHEDULED_LOTS_PATH}`]: () => ({ status: 200, body: [] }),
      [`GET ${CONFLICTS_PATH}`]: () => ({ status: 200, body: [autumnPlacement] }),
      'GET /api/v1/resources': () => ({ status: 200, body: [press1, press2] }),
      [`PUT /api/v1/versions/live/lots/${String(autumnPlacement.lotId)}/placement`]: () => ({ status: 500 }),
    });
    const user = userEvent.setup();
    renderApp('/schedule');

    await user.click(within(await screen.findByRole('table', { name: 'Conflicted placements (1)' })).getByRole('button', { name: 'Move...' }));
    const form = await screen.findByRole('form', { name: /^Move lot/ });
    await user.selectOptions(await within(form).findByLabelText('Machine'), 'Press 2');
    expect(within(form).getByLabelText('Start')).toHaveValue('2026-10-25T02:30');
    await user.click(within(form).getByRole('button', { name: 'Save placement' }));

    await waitFor(() => { expect(sentBody(requests, 'PUT', `/api/v1/versions/live/lots/${String(autumnPlacement.lotId)}/placement`)).toEqual({ resourceId: press2.id, plannedStart: '2026-10-25T01:30:00.000Z' }); });
  });

  it('AC_230 saving a suggested slot that starts in the second occurrence of the repeated autumn hour sends that instant', async () => {
    const requests = stubPlannerApi(
      () => [curingLot],
      () => ({ status: 500 }),
      () => ({
        status: 200,
        body: { lotId: curingLot.id, resource: { id: press2.id, name: press2.name }, plannedStart: '2026-10-25T01:30:00Z', plannedEnd: '2026-10-25T21:00:00Z' },
      }),
    );
    const user = userEvent.setup();
    renderApp('/schedule');

    await user.click(await screen.findByRole('button', { name: 'Place...' }));
    const form = await screen.findByRole('form', { name: /^Place lot/ });
    const finder = await within(form).findByRole('group', { name: 'Find earliest slot' });
    await user.click(within(finder).getByRole('button', { name: 'Find earliest slot' }));
    await user.click(await within(finder).findByRole('button', { name: 'Use suggestion' }));
    expect(within(form).getByLabelText('Start')).toHaveValue('2026-10-25T02:30');
    await user.click(within(form).getByRole('button', { name: 'Save placement' }));

    await waitFor(() => { expect(sentBody(requests, 'PUT', `/api/v1/versions/live/lots/${String(curingLot.id)}/placement`)).toEqual({ resourceId: press2.id, plannedStart: '2026-10-25T01:30:00.000Z' }); });
  });

  it('AC_228 a placement start the page cannot read is a field error, nothing is sent and the entered values stay', async () => {
    const requests = stubPlannerApi(
      () => [curingLot],
      () => ({ status: 500 }),
    );
    const user = userEvent.setup();
    renderApp('/schedule');

    await user.click(await screen.findByRole('button', { name: 'Place...' }));
    const form = await screen.findByRole('form', { name: /^Place lot/ });
    await user.selectOptions(await within(form).findByLabelText('Machine'), 'Press 2');
    await user.type(within(form).getByLabelText('Start'), '20266-11-16T08:00');
    await user.click(within(form).getByRole('button', { name: 'Save placement' }));

    expect(within(form).getByLabelText('Start')).toHaveAccessibleDescription('Enter a date and time the page can read, with a four-digit year.');
    expect(within(form).getByLabelText('Start')).toHaveValue('20266-11-16T08:00');
    expect(within(form).getByLabelText('Machine')).toHaveValue(String(press2.id));
    expect(requests.filter((request) => request.method === 'PUT')).toEqual([]);
  });

  it('AC_228 an earliest-slot search from a time the page cannot read shows a field error and asks nothing, and a readable time searches again', async () => {
    const requests = stubPlannerApi(
      () => [curingLot],
      () => ({ status: 500 }),
      () => ({
        status: 200,
        body: {
          lotId: curingLot.id,
          resource: { id: press2.id, name: press2.name },
          plannedStart: '2026-11-17T07:00:00Z',
          plannedEnd: '2026-11-18T03:30:00Z',
        },
      }),
    );
    const user = userEvent.setup();
    renderApp('/schedule');

    await user.click(await screen.findByRole('button', { name: 'Place...' }));
    const form = await screen.findByRole('form', { name: /^Place lot/ });
    const finder = await within(form).findByRole('group', { name: 'Find earliest slot' });
    // Typing alone must not throw while the page draws.
    await user.type(within(finder).getByLabelText('Not before'), '20266-11-17T08:00');
    expect(screen.getByRole('form', { name: /^Place lot/ })).toBeInTheDocument();
    await user.click(within(finder).getByRole('button', { name: 'Find earliest slot' }));

    expect(within(finder).getByLabelText('Not before')).toHaveAccessibleDescription('Enter a date and time the page can read, with a four-digit year.');
    expect(requests.filter((request) => request.path === EARLIEST_SLOT_PATH)).toEqual([]);

    await user.clear(within(finder).getByLabelText('Not before'));
    await user.type(within(finder).getByLabelText('Not before'), '2026-11-17T08:00');
    await user.click(within(finder).getByRole('button', { name: 'Find earliest slot' }));
    expect(await within(finder).findByText(/^Suggested: Press 2/)).toBeInTheDocument();
    expect(within(finder).getByLabelText('Not before')).not.toBeInvalid();
    expect(requests.filter((request) => request.path === EARLIEST_SLOT_PATH).map((request) => request.query.get('notBefore'))).toEqual(['2026-11-17T07:00:00.000Z']);
  });

  it('AC_233 the placement start and the earliest-slot not-before time step in 15 minutes', async () => {
    stubPlannerApi(() => [curingLot], () => ({ status: 500 }), () => ({ status: 500 }));
    const user = userEvent.setup();
    renderApp('/schedule');

    await user.click(await screen.findByRole('button', { name: 'Place...' }));
    const form = await screen.findByRole('form', { name: /^Place lot/ });
    const finder = await within(form).findByRole('group', { name: 'Find earliest slot' });
    expect(within(form).getByLabelText('Start')).toHaveAttribute('step', '900');
    expect(within(finder).getByLabelText('Not before')).toHaveAttribute('step', '900');
  });

  it('AC_196 AC_197 a Planner finds the earliest slot on any machine or a chosen one and uses it without saving', async () => {
    const requests = stubPlannerApi(
      () => [curingLot],
      () => ({ status: 500 }),
      (request) =>
        request.query.has('resourceId')
          ? { status: 200, body: { lotId: curingLot.id, resource: { id: press2.id, name: press2.name }, plannedStart: '2026-11-17T07:00:00Z', plannedEnd: '2026-11-18T03:30:00Z' } }
          : { status: 200, body: { lotId: curingLot.id, resource: { id: press2.id, name: press2.name }, plannedStart: '2026-11-16T18:00:00Z', plannedEnd: '2026-11-17T14:30:00Z' } },
    );
    const user = userEvent.setup();
    renderApp('/schedule');

    await user.click(await screen.findByRole('button', { name: 'Place...' }));
    const form = await screen.findByRole('form', { name: /^Place lot/ });
    const finder = await within(form).findByRole('group', { name: 'Find earliest slot' });
    const searchMachine = within(finder).getByLabelText('Search on');
    expect(within(searchMachine).getAllByRole('option').map((option) => option.textContent)).toEqual(['Any Curing press', 'Press 2']);
    await user.click(within(finder).getByRole('button', { name: 'Find earliest slot' }));

    expect(await within(finder).findByText('Suggested: Press 2, 16 Nov 2026, 19:00 - 17 Nov 2026, 15:30')).toBeInTheDocument();
    const anySearch = requests.filter((request) => request.path === EARLIEST_SLOT_PATH);
    expect(anySearch.map((request) => request.query.toString())).toEqual(['']);

    await user.selectOptions(searchMachine, 'Press 2');
    // Enter in the time field searches; it does not save the placement form around it.
    await user.type(within(finder).getByLabelText('Not before'), '2026-11-17T08:00');
    await user.type(within(finder).getByLabelText('Not before'), '{Enter}');
    expect(await within(finder).findByText('Suggested: Press 2, 17 Nov 2026, 08:00 - 18 Nov 2026, 04:30')).toBeInTheDocument();
    const chosenSearch = requests.filter((request) => request.path === EARLIEST_SLOT_PATH)[1];
    expect([chosenSearch?.query.get('resourceId'), chosenSearch?.query.get('notBefore')]).toEqual([String(press2.id), '2026-11-17T07:00:00.000Z']);

    await user.click(within(finder).getByRole('button', { name: 'Use suggestion' }));
    expect(within(form).getByLabelText('Machine')).toHaveValue(String(press2.id));
    expect(within(form).getByLabelText('Start')).toHaveValue('2026-11-17T08:00');
    expect(requests.filter((request) => request.method !== 'GET')).toEqual([]);
  });

  it('AC_196 editing the machine or the not-before time after a search hides the suggestion until the next press', async () => {
    stubPlannerApi(
      () => [curingLot],
      () => ({ status: 500 }),
      () => ({
        status: 200,
        body: {
          lotId: curingLot.id,
          resource: { id: press2.id, name: press2.name },
          plannedStart: '2026-11-17T07:00:00Z',
          plannedEnd: '2026-11-18T03:30:00Z',
        },
      }),
    );
    const user = userEvent.setup();
    renderApp('/schedule');

    await user.click(await screen.findByRole('button', { name: 'Place...' }));
    const form = await screen.findByRole('form', { name: /^Place lot/ });
    const finder = await within(form).findByRole('group', { name: 'Find earliest slot' });
    await user.click(within(finder).getByRole('button', { name: 'Find earliest slot' }));
    expect(await within(finder).findByText(/^Suggested: Press 2/)).toBeInTheDocument();

    await user.type(within(finder).getByLabelText('Not before'), '2026-11-17T08:00');
    expect(within(finder).queryByText(/^Suggested:/)).not.toBeInTheDocument();
    await user.click(within(finder).getByRole('button', { name: 'Find earliest slot' }));
    expect(await within(finder).findByText(/^Suggested: Press 2/)).toBeInTheDocument();

    await user.selectOptions(within(finder).getByLabelText('Search on'), 'Press 2');
    expect(within(finder).queryByText(/^Suggested:/)).not.toBeInTheDocument();
  });

  it('AC_241 pressing Find earliest slot again with the same inputs fetches a fresh answer even after editing and restoring a field', async () => {
    let searchCalls = 0;
    const answers = [
      {
        lotId: curingLot.id,
        resource: { id: press2.id, name: press2.name },
        plannedStart: '2026-11-17T07:00:00Z',
        plannedEnd: '2026-11-18T03:30:00Z',
      },
      {
        lotId: curingLot.id,
        resource: { id: press2.id, name: press2.name },
        plannedStart: '2026-11-17T08:00:00Z',
        plannedEnd: '2026-11-18T04:30:00Z',
      },
      {
        lotId: curingLot.id,
        resource: { id: press2.id, name: press2.name },
        plannedStart: '2026-11-17T09:00:00Z',
        plannedEnd: '2026-11-18T05:30:00Z',
      },
    ];
    stubPlannerApi(
      () => [curingLot],
      () => ({ status: 500 }),
      () => ({ status: 200, body: answers[searchCalls++] }),
    );
    const user = userEvent.setup();
    renderApp('/schedule');

    await user.click(await screen.findByRole('button', { name: 'Place...' }));
    const form = await screen.findByRole('form', { name: /^Place lot/ });
    const finder = await within(form).findByRole('group', { name: 'Find earliest slot' });

    await user.click(within(finder).getByRole('button', { name: 'Find earliest slot' }));
    expect(await within(finder).findByText(/^Suggested: Press 2, 17 Nov 2026, 08:00/)).toBeInTheDocument();

    // Edit and restore the field so search resets to null while the inputs match the first search.
    const notBefore = within(finder).getByLabelText('Not before');
    await user.type(notBefore, '2026-11-17T08:00');
    await user.clear(notBefore);

    await user.click(within(finder).getByRole('button', { name: 'Find earliest slot' }));
    expect(await within(finder).findByText(/^Suggested: Press 2, 17 Nov 2026, 09:00/)).toBeInTheDocument();

    await user.click(within(finder).getByRole('button', { name: 'Find earliest slot' }));
    expect(await within(finder).findByText(/^Suggested: Press 2, 17 Nov 2026, 10:00/)).toBeInTheDocument();
    expect(searchCalls).toBe(3);
  });

  it('AC_198 a rejected search shows the problem and every broken rule, and the placement fields keep their values', async () => {
    let searchAnswer: FakeApiAnswer = problem(422, 'slot.none', 'No machine that was searched has a free slot for this lot within 90 days after the search start.');
    stubPlannerApi(
      () => [curingLot],
      () => ({ status: 500 }),
      () => searchAnswer,
    );
    const user = userEvent.setup();
    renderApp('/schedule');

    await user.click(await screen.findByRole('button', { name: 'Place...' }));
    const form = await screen.findByRole('form', { name: /^Place lot/ });
    await user.selectOptions(await within(form).findByLabelText('Machine'), 'Press 2');
    await user.type(within(form).getByLabelText('Start'), '2026-11-16T08:00');
    const finder = within(form).getByRole('group', { name: 'Find earliest slot' });
    await user.click(within(finder).getByRole('button', { name: 'Find earliest slot' }));

    expect(await within(finder).findByRole('alert')).toHaveTextContent('No machine that was searched has a free slot for this lot within 90 days after the search start.');
    expect(within(finder).queryByRole('button', { name: 'Use suggestion' })).not.toBeInTheDocument();

    searchAnswer = {
      status: 422,
      body: {
        status: 422,
        code: 'rule.R8.cancelled',
        detail: "The lot's order is cancelled, so the lot cannot be placed.",
        rule: 'R8',
        conflict: { type: 'lot', id: curingLot.id },
        violations: [{ rule: 'R8', code: 'rule.R8.cancelled', conflict: { type: 'lot', id: curingLot.id }, detail: "The lot's order is cancelled, so the lot cannot be placed.", earliestAllowedStart: null }],
      },
    };
    await user.click(within(finder).getByRole('button', { name: 'Find earliest slot' }));
    expect(await within(finder).findByText('rule.R8.cancelled')).toBeInTheDocument();
    expect(within(within(finder).getByRole('list', { name: 'Broken rules' })).getAllByRole('listitem').map((item) => item.textContent)).toEqual([
      "The lot's order is cancelled, so the lot cannot be placed. rule.R8.cancelled",
    ]);
    expect(within(form).getByLabelText('Machine')).toHaveValue(String(press2.id));
    expect(within(form).getByLabelText('Start')).toHaveValue('2026-11-16T08:00');
  });

  it('AC_181 a rejected placement lists every broken rule with the earliest allowed start and keeps the entered values', async () => {
    stubPlannerApi(
      () => [curingLot],
      () => ({
        status: 422,
        body: {
          status: 422,
          code: 'rule.R2.overlap',
          detail: 'The lot would overlap another placement on this machine.',
          rule: 'R2',
          conflict: { type: 'placement', id: 40 },
          violations: [
            { rule: 'R2', code: 'rule.R2.overlap', conflict: { type: 'placement', id: 40 }, detail: 'The lot would overlap another placement on this machine.', earliestAllowedStart: null },
            {
              rule: 'R4',
              code: 'rule.R4.dependency',
              conflict: { type: 'lot', id: 51 },
              detail: 'The lot would start before a lot of an earlier stage ends, counting the lag.',
              earliestAllowedStart: '2026-11-16T09:00:00Z',
            },
          ],
        },
      }),
    );
    const user = userEvent.setup();
    renderApp('/schedule');

    await user.click(await screen.findByRole('button', { name: 'Place...' }));
    const form = await screen.findByRole('form', { name: /^Place lot/ });
    await user.selectOptions(await within(form).findByLabelText('Machine'), 'Press 2');
    await user.type(within(form).getByLabelText('Start'), '2026-11-16T08:00');
    await user.click(within(form).getByRole('button', { name: 'Save placement' }));

    expect(await within(form).findByRole('alert')).toHaveTextContent('The lot would overlap another placement on this machine.');
    expect(within(within(form).getByRole('list', { name: 'Broken rules' })).getAllByRole('listitem').map((item) => item.textContent)).toEqual([
      'The lot would overlap another placement on this machine. rule.R2.overlap',
      'The lot would start before a lot of an earlier stage ends, counting the lag. Earliest allowed start: 16 Nov 2026, 10:00. rule.R4.dependency',
    ]);
    expect(within(form).getByLabelText('Machine')).toHaveValue(String(press2.id));
    expect(within(form).getByLabelText('Start')).toHaveValue('2026-11-16T08:00');
  });

  it('AC_171 converts plant-local DST fall-back and spring-forward times to UTC when placing a lot', async () => {
    const requests = stubPlannerApi(
      () => [curingLot],
      (request) => ({
        status: 200,
        body: {
          placementId: 101,
          lotId: curingLot.id,
          resourceId: press2.id,
          plannedStart: (request.body as { plannedStart: string }).plannedStart,
          plannedEnd: '2026-10-25T04:30:00Z',
        },
      }),
    );
    const user = userEvent.setup();
    renderApp('/schedule');

    // Fall-back ambiguous local time (2026-10-25 02:30 in Europe/Berlin) -> first occurrence 00:30Z.
    await user.click(await screen.findByRole('button', { name: 'Place...' }));
    const form = await screen.findByRole('form', { name: /^Place lot/ });
    await user.selectOptions(await within(form).findByLabelText('Machine'), 'Press 2');
    await user.type(within(form).getByLabelText('Start'), '2026-10-25T02:30');
    await user.click(within(form).getByRole('button', { name: 'Save placement' }));

    await waitFor(() => {
      expect(sentBody(requests, 'PUT', `/api/v1/versions/live/lots/${String(curingLot.id)}/placement`)).toEqual({
        resourceId: press2.id,
        plannedStart: '2026-10-25T00:30:00.000Z',
      });
    });
  });
});

const press1: ResourceViewResponse = { id: 6, name: 'Press 1', resourceType: curing, calendar: { id: 1, name: 'Plant default' }, isActive: true, status: 'Down' };
const press2: ResourceViewResponse = { id: 7, name: 'Press 2', resourceType: curing, calendar: { id: 1, name: 'Plant default' }, isActive: true, status: 'Idle' };

const EARLIEST_SLOT_PATH = `/api/v1/versions/live/lots/${String(curingLot.id)}/earliest-slot`;

function stubPlannerApi(
  unscheduledLots: () => UnscheduledLotResponse[],
  placeLot: (request: FakeApiRequest) => FakeApiAnswer,
  earliestSlot: (request: FakeApiRequest) => FakeApiAnswer = () => {
    throw new Error('The test did not expect an earliest-slot search.');
  },
) {
  return stubApi({
    [`GET ${EARLIEST_SLOT_PATH}`]: earliestSlot,
    'GET /api/v1/me': () => ({ status: 200, body: plannerUser }),
    [`GET ${UNSCHEDULED_LOTS_PATH}`]: () => ({ status: 200, body: unscheduledLots() }),
    [`GET ${CONFLICTS_PATH}`]: () => ({ status: 200, body: [] }),
    'GET /api/v1/resources': () => ({ status: 200, body: [press2] }),
    [`PUT /api/v1/versions/live/lots/${String(curingLot.id)}/placement`]: placeLot,
  });
}
