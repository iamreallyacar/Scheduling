import type { RoutingResponse } from '../api/generated';

/** The routing for reading only. */
export function RoutingTables({ routing }: { routing: RoutingResponse }) {
  if (routing.stages.length === 0) {
    return <p className="page-message">This product has no routing yet.</p>;
  }
  return (
    <div className="detail-sections">
      <section className="section-card" aria-labelledby="routing-stages-heading">
        <div className="section-card-header">
          <h2 id="routing-stages-heading">Stages</h2>
        </div>
        <div className="section-card-body">
          <div className="table-scroll">
            <table aria-labelledby="routing-stages-heading">
              <thead>
                <tr>
                  <th scope="col">Stage</th>
                  <th scope="col">Machine type</th>
                  <th scope="col">Setup minutes</th>
                  <th scope="col">Cycle minutes</th>
                  <th scope="col">Units per cycle</th>
                </tr>
              </thead>
              <tbody>
                {routing.stages.map((stage) => (
                  <tr key={stage.sequenceNo}>
                    <th scope="row">Stage {stage.sequenceNo}</th>
                    <td>{stage.resourceType.name}</td>
                    <td>{stage.setupMinutes}</td>
                    <td>{stage.cycleMinutes}</td>
                    <td>{stage.unitsPerCycle}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      </section>
      <section className="section-card" aria-labelledby="routing-dependencies-heading">
        <div className="section-card-header">
          <h2 id="routing-dependencies-heading">Dependencies</h2>
        </div>
        <div className="section-card-body">
          {routing.dependencies.length === 0 ? (
            <p className="page-message section-empty">No dependencies: every stage may start at any time.</p>
          ) : (
            <div className="table-scroll">
              <table aria-labelledby="routing-dependencies-heading">
                <thead>
                  <tr>
                    <th scope="col">Predecessor stage</th>
                    <th scope="col">Successor stage</th>
                    <th scope="col">Minimum lag (minutes)</th>
                  </tr>
                </thead>
                <tbody>
                  {routing.dependencies.map((dependency) => (
                    <tr key={`${String(dependency.predecessorSequenceNo)}-${String(dependency.successorSequenceNo)}`}>
                      <td>Stage {dependency.predecessorSequenceNo}</td>
                      <td>Stage {dependency.successorSequenceNo}</td>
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
