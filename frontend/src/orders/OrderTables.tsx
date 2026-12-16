import type { OrderResponse } from '../api/generated';
import { PlantTime } from '../calendar/PlantTime';
import { lotTitle } from '../schedule/lotTitle';
import type { PlacementTarget } from '../schedule/placementTarget';
import type { ProgressTarget } from './LotProgressForm';
import { LotStatusPill } from './OrderStatusText';
import { STARTED_LOT_NOTE } from './orderValues';

/** What a Planner can open for a lot. */
interface LotActions {
  openPlacement: (target: PlacementTarget) => void;
  openProgress: (target: ProgressTarget) => void;
}

interface OrderTablesProps {
  order: OrderResponse;
  /** Null when the user may not plan. */
  lotActions: LotActions | null;
}

/**
 * The generated operations, their lots with the status the server derived, their live placement
 * and their progress, and the dependencies between them.
 */
export function OrderTables({ order, lotActions }: OrderTablesProps) {
  return (
    <div className="detail-sections">
      <section className="section-card" aria-labelledby="operations-heading">
        <div className="section-card-header">
          <h2 id="operations-heading">Operations</h2>
        </div>
        <div className="section-card-body">
          <div className="table-scroll">
            <table aria-labelledby="operations-heading">
              <thead>
                <tr>
                  <th scope="col">Stage</th>
                  <th scope="col">Machine type</th>
                  <th scope="col">Quantity</th>
                  <th scope="col">Setup minutes</th>
                  <th scope="col">Cycle minutes</th>
                  <th scope="col">Units per cycle</th>
                </tr>
              </thead>
              <tbody>
                {order.operations.map((operation) => (
                  <tr key={operation.id}>
                    <th scope="row">{operation.sequenceNo}</th>
                    <td>{operation.resourceType.name}</td>
                    <td>{operation.quantity}</td>
                    <td>{operation.setupMinutes}</td>
                    <td>{operation.cycleMinutes}</td>
                    <td>{operation.unitsPerCycle}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      </section>

      <section className="section-card" aria-labelledby="lots-heading">
        <div className="section-card-header">
          <h2 id="lots-heading">Lots</h2>
        </div>
        <div className="section-card-body">
          <div className="table-scroll">
            <table aria-labelledby="lots-heading">
              <thead>
                <tr>
                  <th scope="col">Stage</th>
                  <th scope="col">Lot</th>
                  <th scope="col">Quantity</th>
                  <th scope="col">Duration (minutes)</th>
                  <th scope="col">Status</th>
                  <th scope="col">Machine</th>
                  <th scope="col">Planned start</th>
                  <th scope="col">Planned end</th>
                  <th scope="col">Actual start</th>
                  <th scope="col">Actual end</th>
                  {lotActions !== null && <th scope="col">Actions</th>}
                </tr>
              </thead>
              <tbody>
                {order.operations.flatMap((operation) =>
                  operation.lots.map((lot) => (
                    <tr key={lot.id}>
                      <th scope="row">{operation.sequenceNo}</th>
                      <td>{lot.lotNo}</td>
                      <td>{lot.quantity}</td>
                      <td>{lot.durationMinutes}</td>
                      <td>
                        <LotStatusPill status={lot.status} />
                      </td>
                      <td>{lot.placement?.resource.name}</td>
                      <td>{lot.placement !== null && <PlantTime value={lot.placement.plannedStart} />}</td>
                      <td>{lot.placement !== null && <PlantTime value={lot.placement.plannedEnd} />}</td>
                      <td>{lot.actualStart !== null && <PlantTime value={lot.actualStart} />}</td>
                      <td>{lot.actualEnd !== null && <PlantTime value={lot.actualEnd} />}</td>
                      {lotActions !== null && (
                        <td className="row-actions">
                          {/* Only a placed lot can be refused for having started: an unplaced one of a cancelled order has nothing to say(R8). */}
                          {!lot.actions.canChangePlacement && lot.placement !== null && <span>{STARTED_LOT_NOTE}</span>}
                          {lot.actions.canChangePlacement && (
                            <button
                              type="button"
                              onClick={() => {
                                lotActions.openPlacement({
                                  lotId: lot.id,
                                  orderNo: order.orderNo,
                                  sequenceNo: operation.sequenceNo,
                                  resourceType: operation.resourceType,
                                  lotNo: lot.lotNo,
                                  quantity: lot.quantity,
                                  durationMinutes: lot.durationMinutes,
                                  placement: lot.placement === null ? null : { resourceId: lot.placement.resource.id, plannedStart: lot.placement.plannedStart },
                                });
                              }}
                            >
                              {lot.placement === null ? 'Place...' : 'Move...'}
                            </button>
                          )}
                          {lot.actions.canRecordProgress && (
                            <button
                              type="button"
                              onClick={() => {
                                lotActions.openProgress({
                                  lotId: lot.id,
                                  title: lotTitle({ orderNo: order.orderNo, sequenceNo: operation.sequenceNo, resourceType: operation.resourceType, lotNo: lot.lotNo }),
                                  actualStart: lot.actualStart,
                                  actualEnd: lot.actualEnd,
                                });
                              }}
                            >
                              Progress...
                            </button>
                          )}
                        </td>
                      )}
                    </tr>
                  )),
                )}
              </tbody>
            </table>
          </div>
        </div>
      </section>

      <section className="section-card" aria-labelledby="dependencies-heading">
        <div className="section-card-header">
          <h2 id="dependencies-heading">Dependencies</h2>
        </div>
        <div className="section-card-body">
          {order.dependencies.length === 0 ? (
            <p className="page-message section-empty">The stages do not wait for each other.</p>
          ) : (
            <div className="table-scroll">
              <table aria-labelledby="dependencies-heading">
                <thead>
                  <tr>
                    <th scope="col">Predecessor stage</th>
                    <th scope="col">Successor stage</th>
                    <th scope="col">Minimum lag (minutes)</th>
                  </tr>
                </thead>
                <tbody>
                  {order.dependencies.map((dependency) => (
                    <tr key={`${String(dependency.predecessorSequenceNo)}-${String(dependency.successorSequenceNo)}`}>
                      <td>{dependency.predecessorSequenceNo}</td>
                      <td>{dependency.successorSequenceNo}</td>
                      <td>{dependency.minLagMinutes}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </div>
      </section>
    </div>
  );
}
