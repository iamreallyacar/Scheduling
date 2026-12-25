import { useMutation } from '@tanstack/react-query';
import { useState } from 'react';
import type { ScheduleVersionResponse } from '../api/generated';
import { createScheduleVersion, deleteScheduleVersion, renameScheduleVersion } from '../api/generated/endpoints.gen';
import { problemOf } from '../api/problem';
import { SCHEDULE_VERSION } from '../api/scheduleVersion';
import { useSignedInUser } from '../auth/signedInUser';
import { TextField } from '../forms/Fields';
import { ProblemSummary } from '../forms/ProblemSummary';
import { ScenarioDiffPanel } from './ScenarioDiffPanel';

interface ScenarioSwitcherBarProps {
  versions: readonly ScheduleVersionResponse[];
  selectedVersionId: string;
  selectedVersion: ScheduleVersionResponse | undefined;
  onSelectVersion: (versionId: string) => void;
}

type ScenarioFormMode = 'none' | 'create' | 'rename' | 'delete' | 'diff';

export function ScenarioSwitcherBar({ versions, selectedVersionId, selectedVersion, onSelectVersion }: ScenarioSwitcherBarProps) {
  const { canPlan } = useSignedInUser();
  const [mode, setMode] = useState<ScenarioFormMode>('none');
  const [name, setName] = useState('');
  const [sourceVersionId, setSourceVersionId] = useState(SCHEDULE_VERSION);

  const createMutation = useMutation({
    mutationFn: () => createScheduleVersion({ name, sourceVersionId }),
    onSuccess: (created) => {
      setMode('none');
      setName('');
      onSelectVersion(String(created.id));
    },
  });

  const renameMutation = useMutation({
    mutationFn: () => renameScheduleVersion(selectedVersionId, { name }),
    onSuccess: () => {
      setMode('none');
      setName('');
    },
  });

  const deleteMutation = useMutation({
    mutationFn: () => deleteScheduleVersion(selectedVersionId),
    meta: { deletedQueryKey: ['versions', selectedVersionId] },
    onSuccess: () => {
      setMode('none');
      onSelectVersion(SCHEDULE_VERSION);
    },
  });

  const problem = problemOf(createMutation.error) ?? problemOf(renameMutation.error) ?? problemOf(deleteMutation.error);
  const canRename = canPlan && (selectedVersion?.actions.canRename ?? false);
  const canDelete = canPlan && (selectedVersion?.actions.canDelete ?? false);

  const resetMutations = () => {
    createMutation.reset();
    renameMutation.reset();
    deleteMutation.reset();
  };

  return (
    <div className="scenario-controls">
      <div className="scenario-bar" role="region" aria-label="Schedule version">
        <label htmlFor="schedule-version-select" className="scenario-bar-label">
          Version
        </label>
        <select
          id="schedule-version-select"
          aria-label="Schedule version"
          value={selectedVersion?.isLive ? SCHEDULE_VERSION : selectedVersionId}
          onChange={(event) => {
            resetMutations();
            setMode('none');
            onSelectVersion(event.target.value);
          }}
        >
          {selectedVersion === undefined && versions.length > 0 && (
            <option value={selectedVersionId} disabled>
              Unknown scenario ({selectedVersionId})
            </option>
          )}
          {versions.map((version) => (
            <option key={version.id} value={version.isLive ? SCHEDULE_VERSION : String(version.id)}>
              {version.isLive ? 'Live' : version.name}
            </option>
          ))}
        </select>

        {canPlan && (
          <div className="scenario-bar-actions">
            <button
              type="button"
              onClick={() => {
                resetMutations();
                setName('');
                setSourceVersionId(selectedVersion?.isLive ? SCHEDULE_VERSION : selectedVersionId);
                setMode('create');
              }}
            >
              New scenario
            </button>
            {canRename && (
              <button
                type="button"
                onClick={() => {
                  resetMutations();
                  setName(selectedVersion?.name ?? '');
                  setMode('rename');
                }}
              >
                Rename
              </button>
            )}
            {canDelete && (
              <button
                type="button"
                className="danger"
                onClick={() => {
                  resetMutations();
                  setMode('delete');
                }}
              >
                Delete
              </button>
            )}
          </div>
        )}
      </div>

      {selectedVersion !== undefined && !selectedVersion.isLive && (
        <div className="scenario-banner" role="status">
          <div className="scenario-banner-text">
            <strong>Scenario sandbox: {selectedVersion.name}</strong>
            <span>Changes here do not affect the live schedule.</span>
          </div>
          <div className="scenario-banner-actions">
            <button
              type="button"
              className="primary"
              onClick={() => {
                resetMutations();
                setMode(mode === 'diff' ? 'none' : 'diff');
              }}
            >
              {canPlan ? 'Review diff & publish' : 'Review diff'}
            </button>
            <button
              type="button"
              onClick={() => {
                resetMutations();
                setMode('none');
                onSelectVersion(SCHEDULE_VERSION);
              }}
            >
              Switch to Live
            </button>
          </div>
        </div>
      )}

      {mode === 'diff' && selectedVersion !== undefined && !selectedVersion.isLive && (
        <ScenarioDiffPanel
          versionId={selectedVersionId}
          onClose={() => {
            setMode('none');
          }}
          onPublished={() => {
            setMode('none');
            onSelectVersion(SCHEDULE_VERSION);
          }}
        />
      )}

      {mode === 'create' && (
        <form
          className="scenario-form"
          aria-label="New scenario"
          onSubmit={(event) => {
            event.preventDefault();
            createMutation.mutate();
          }}
        >
          <ProblemSummary problem={problem} />
          <div className="scenario-form-fields">
            <TextField label="Scenario name" name="name" value={name} onChange={setName} problem={problem} />
            <label>
              Clone from
              <select value={sourceVersionId} onChange={(event) => { setSourceVersionId(event.target.value); }}>
                {versions.map((version) => (
                  <option key={version.id} value={version.isLive ? SCHEDULE_VERSION : String(version.id)}>
                    {version.isLive ? 'Live' : version.name}
                  </option>
                ))}
              </select>
            </label>
            <div className="scenario-form-buttons">
              <button type="submit" className="primary" disabled={createMutation.isPending}>
                Create scenario
              </button>
              <button
                type="button"
                onClick={() => {
                  resetMutations();
                  setMode('none');
                }}
              >
                Cancel
              </button>
            </div>
          </div>
        </form>
      )}

      {mode === 'rename' && selectedVersion !== undefined && (
        <form
          className="scenario-form"
          aria-label="Rename scenario"
          onSubmit={(event) => {
            event.preventDefault();
            renameMutation.mutate();
          }}
        >
          <ProblemSummary problem={problem} />
          <div className="scenario-form-fields">
            <TextField label="New name" name="name" value={name} onChange={setName} problem={problem} />
            <div className="scenario-form-buttons">
              <button type="submit" className="primary" disabled={renameMutation.isPending}>
                Save name
              </button>
              <button
                type="button"
                onClick={() => {
                  resetMutations();
                  setMode('none');
                }}
              >
                Cancel
              </button>
            </div>
          </div>
        </form>
      )}

      {mode === 'delete' && selectedVersion !== undefined && (
        <div className="scenario-form" role="alertdialog" aria-label="Delete scenario">
          <ProblemSummary problem={problem} />
          <p>
            Delete scenario <strong>{selectedVersion.name}</strong>? All placements in this scenario will be permanently removed. The live schedule is not
            affected.
          </p>
          <div className="scenario-form-buttons">
            <button
              type="button"
              className="danger"
              disabled={deleteMutation.isPending}
              onClick={() => {
                deleteMutation.mutate();
              }}
            >
              Confirm delete
            </button>
            <button
              type="button"
              onClick={() => {
                resetMutations();
                setMode('none');
              }}
            >
              Cancel
            </button>
          </div>
        </div>
      )}
    </div>
  );
}
