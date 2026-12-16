import { useState } from 'react';
import { Link, useParams } from 'react-router';
import type { ResourceViewResponse, UnavailabilityResponse } from '../api/generated';
import { useSignedInUser } from '../auth/signedInUser';
import { usePlantTimeZone } from '../calendar/plantTimeZone';
import { QueryResult } from '../forms/QueryResult';
import { NotFoundPage } from '../shell/NotFoundPage';
import { useMachine, useUnavailabilities } from './machineQueries';
import { MachineStatusPill } from './MachineStatusPill';
import { UnavailabilityForm } from './UnavailabilityForm';
import { UnavailabilityTable } from './UnavailabilityTable';

// One machine with the status the server derived and its unavailabilities.
//. Everyone reads; a Planner records unavailabilities.
export function MachinePage() {
  const resourceId = Number(useParams()['machineId']);
  return Number.isInteger(resourceId) ? <MachineView resourceId={resourceId} /> : <NotFoundPage />;
}

function MachineView({ resourceId }: { resourceId: number }) {
  const machine = useMachine(resourceId);
  return (
    <section aria-labelledby="machine-heading">
      <p>
        <Link to="/machines">Back to machines</Link>
      </p>
      <QueryResult query={machine}>{(loadedMachine) => <LoadedMachine machine={loadedMachine} />}</QueryResult>
    </section>
  );
}

function LoadedMachine({ machine }: { machine: ResourceViewResponse }) {
  const timeZone = usePlantTimeZone();
  const { canPlan } = useSignedInUser();
  const unavailabilities = useUnavailabilities(machine.id);
  const [unavailabilityInForm, setUnavailabilityInForm] = useState<UnavailabilityResponse | 'new' | null>(null);

  return (
    <>
      <h1 id="machine-heading">{machine.name}</h1>
      <p className="page-message">Times in {timeZone}</p>
      <dl className="metadata-grid">
        <div className="metadata-item">
          <dt>Type</dt>
          <dd>{machine.resourceType.name}</dd>
        </div>
        <div className="metadata-item">
          <dt>Calendar</dt>
          <dd>{machine.calendar.name}</dd>
        </div>
        <div className="metadata-item">
          <dt>Active</dt>
          <dd>{machine.isActive ? 'Yes' : 'No'}</dd>
        </div>
        <div className="metadata-item">
          <dt>Status</dt>
          <dd>
            <MachineStatusPill status={machine.status} />
          </dd>
        </div>
      </dl>
      <section className="section-card" aria-label="Unavailability">
        <div className="section-card-header">
          <h2>Unavailability</h2>
          {canPlan && unavailabilityInForm === null && (
            <button
              type="button"
              onClick={() => {
                setUnavailabilityInForm('new');
              }}
            >
              Record unavailability
            </button>
          )}
        </div>
        <div className="section-card-body">
          <QueryResult query={unavailabilities}>
            {(loadedUnavailabilities) => (
              <UnavailabilityTable
                resourceId={machine.id}
                unavailabilities={loadedUnavailabilities}
                canEdit={canPlan}
                onEdit={setUnavailabilityInForm}
              />
            )}
          </QueryResult>
        </div>
      </section>
      {unavailabilityInForm !== null && (
        <UnavailabilityForm
          // A new key gives the form fresh state when another unavailability is chosen.
          key={unavailabilityInForm === 'new' ? 'new' : unavailabilityInForm.id}
          resourceId={machine.id}
          unavailability={unavailabilityInForm === 'new' ? null : unavailabilityInForm}
          onClose={() => {
            setUnavailabilityInForm(null);
          }}
        />
      )}
    </>
  );
}
