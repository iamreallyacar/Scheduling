import { useMutation } from '@tanstack/react-query';
import { useState } from 'react';
import { Link } from 'react-router';
import type { PlacementDeltaSideResponse } from '../api/generated';
import { publishScheduleVersion } from '../api/generated/endpoints.gen';
import { problemOf } from '../api/problem';
import { useSignedInUser } from '../auth/signedInUser';
import { PlantTime } from '../calendar/PlantTime';
import { ProblemSummary } from '../forms/ProblemSummary';
import { QueryResult } from '../forms/QueryResult';
import { useScenarioDiff } from './scheduleQueries';

interface ScenarioDiffPanelProps {
  versionId: string;
  onClose: () => void;
  onPublished: () => void;
}

const PUBLISH_STALE_CODE = 'version.publish_stale';

function formatDelta(delta: number): string {
  if (delta > 0) {
    return `+${String(delta)}`;
  }
  return String(delta);
}

function SlotSummary({ side }: { side: PlacementDeltaSideResponse | null | undefined }) {
  if (side === null || side === undefined) {
    return <span className="muted">—</span>;
  }
  return (
    <span>
      {side.resource.name} · <PlantTime value={side.plannedStart} /> – <PlantTime value={side.plannedEnd} />
    </span>
  );
}

export function ScenarioDiffPanel({ versionId, onClose, onPublished }: ScenarioDiffPanelProps) {
  const { canPlan } = useSignedInUser();
  const [deleteAfterPublish, setDeleteAfterPublish] = useState(false);
  const diffQuery = useScenarioDiff(versionId, true);

  const publishMutation = useMutation({
    mutationFn: (liveFingerprint: string) =>
      publishScheduleVersion(versionId, {
        liveFingerprint,
        deleteScenarioAfterPublish: deleteAfterPublish,
      }),
    ...(deleteAfterPublish ? { meta: { deletedQueryKey: ['versions', versionId] } } : {}),
    onSuccess: () => {
      onPublished();
    },
  });

  const publishProblem = problemOf(publishMutation.error);
  const isStale = publishProblem?.code === PUBLISH_STALE_CODE;

  const refreshDiff = () => {
    publishMutation.reset();
    void diffQuery.refetch();
  };

  return (
    <section className="scenario-diff-panel" aria-label="Scenario diff and publish">
      <div className="scenario-diff-header">
        <h2>Scenario diff vs. Live</h2>
        <div className="scenario-form-buttons">
          <button type="button" onClick={refreshDiff} disabled={diffQuery.isFetching}>
            Refresh diff
          </button>
          <button type="button" onClick={onClose}>
            Close
          </button>
        </div>
      </div>

      <QueryResult query={diffQuery}>
        {(diff) => (
          <div className="scenario-diff-body">
            <div className="scenario-diff-kpis" aria-label="KPI deltas">
              <div className="scenario-diff-kpi">
                <span className="scenario-diff-kpi-label">Scheduled lots</span>
                <strong className="num">
                  {diff.kpis.liveScheduledLots} → {diff.kpis.scenarioScheduledLots} ({formatDelta(diff.kpis.scheduledLotsDelta)})
                </strong>
              </div>
              <div className="scenario-diff-kpi">
                <span className="scenario-diff-kpi-label">Unscheduled lots</span>
                <strong className="num">
                  {diff.kpis.liveUnscheduledLots} → {diff.kpis.scenarioUnscheduledLots} ({formatDelta(diff.kpis.unscheduledLotsDelta)})
                </strong>
              </div>
              <div className="scenario-diff-kpi">
                <span className="scenario-diff-kpi-label">Late orders</span>
                <strong className="num">
                  {diff.kpis.liveLateOrders} → {diff.kpis.scenarioLateOrders} ({formatDelta(diff.kpis.lateOrdersDelta)})
                </strong>
              </div>
              <div className="scenario-diff-kpi">
                <span className="scenario-diff-kpi-label">Conflicts</span>
                <strong className="num">
                  {diff.kpis.liveConflicts} → {diff.kpis.scenarioConflicts} ({formatDelta(diff.kpis.conflictsDelta)})
                </strong>
              </div>
            </div>

            {diff.blockers.length > 0 && (
              <div className="scenario-diff-blockers" role="alert">
                <h3>Publish blockers ({diff.blockers.length})</h3>
                <ul>
                  {diff.blockers.map((blocker, index) => (
                    <li key={`${String(blocker.lotId)}-${blocker.code}-${String(index)}`}>
                      <strong>{blocker.rule}</strong>{' '}
                      <Link to={`/orders/${String(blocker.orderId)}`}>
                        {blocker.orderNo} · Stage {blocker.sequenceNo} · Lot {blocker.lotNo}
                      </Link>
                      {blocker.resource !== null && blocker.resource !== undefined ? ` (${blocker.resource.name})` : ''}: {blocker.detail}
                    </li>
                  ))}
                </ul>
              </div>
            )}

            {isStale && (
              <div className="problem" role="alert">
                <p>{publishProblem.detail}</p>
                <button type="button" onClick={refreshDiff}>
                  Refresh diff
                </button>
              </div>
            )}

            {!isStale && <ProblemSummary problem={publishProblem} />}

            <div className="scenario-diff-deltas">
              <h3>Placement changes ({diff.deltas.length})</h3>
              {diff.deltas.length === 0 ? (
                <p className="muted">No placement differences from Live.</p>
              ) : (
                <div className="table-wrap">
                  <table>
                    <thead>
                      <tr>
                        <th>Change</th>
                        <th>Lot</th>
                        <th>Live</th>
                        <th>Scenario</th>
                      </tr>
                    </thead>
                    <tbody>
                      {diff.deltas.map((delta) => (
                        <tr key={delta.lotId}>
                          <td>
                            <span className={`pill pill-${delta.kind.toLowerCase()}`}>{delta.kind}</span>
                          </td>
                          <td>
                            <Link to={`/orders/${String(delta.orderId)}`}>
                              {delta.orderNo} · Stage {delta.sequenceNo} · Lot {delta.lotNo}
                            </Link>
                          </td>
                          <td>
                            <SlotSummary side={delta.livePlacement} />
                          </td>
                          <td>
                            <SlotSummary side={delta.scenarioPlacement} />
                          </td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}
            </div>

            {canPlan && (
              <div className="scenario-diff-publish-bar">
                <label className="scenario-diff-checkbox">
                  <input
                    type="checkbox"
                    checked={deleteAfterPublish}
                    onChange={(event) => {
                      setDeleteAfterPublish(event.target.checked);
                    }}
                  />
                  Delete scenario after publish
                </label>
                <button
                  type="button"
                  className="primary"
                  disabled={!diff.canPublish || publishMutation.isPending || isStale || diffQuery.isFetching}
                  onClick={() => {
                    publishMutation.mutate(diff.liveFingerprint);
                  }}
                >
                  {publishMutation.isPending ? 'Publishing…' : 'Publish to Live'}
                </button>
              </div>
            )}
          </div>
        )}
      </QueryResult>
    </section>
  );
}
