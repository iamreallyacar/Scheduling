import type { PointerEvent as ReactPointerEvent, RefObject } from 'react';
import type { PlacementPreviewResponse, TimelinePlacementResponse, TimelineResponse } from '../api/generated';
import type { ApiProblem, RuleViolation } from '../api/problem';
import { QueryResult } from '../forms/QueryResult';
import { LotPopover } from './LotPopover';
import { placementTargetOf, type PlacementTarget } from './placementTarget';
import { barsOf } from './timelineBars';
import { TimelineChart, type ProposedTimelineBar } from './TimelineChart';
import type { TimelineZoom } from './timelineRange';
import { TimelineToolbar } from './TimelineToolbar';
import type { ActiveDragState } from './useTimelineDrag';
import type { TimelineView } from './useTimelineView';
import { ViolationList } from './ViolationList';

// A placement the loaded conflict list does not hold breaks no rule.
const NO_VIOLATIONS: readonly RuleViolation[] = [];

interface DropError {
  label: string;
  problem: ApiProblem;
}

interface ScheduleTimelineProps {
  view: TimelineView;
  nowMs: number;
  /** Opens the placement form; null when the user cannot plan. */
  onMove: ((target: PlacementTarget) => void) | null;
  onPrevious: () => void;
  onToday: () => void;
  onNext: () => void;
  onZoom: (zoom: TimelineZoom) => void;
  viewportRef?: RefObject<HTMLDivElement | null>;
  activeDrag?: ActiveDragState | null;
  dragPreview?: PlacementPreviewResponse | null;
  onStartPlacementDrag?: ((event: ReactPointerEvent<HTMLElement>, placement: TimelinePlacementResponse, resourceId: number, grabOffsetMs: number) => void) | null;
  consumeSuppressClick?: () => boolean;
  dropError?: DropError | null;
  onDismissDropError?: () => void;
  proposedBars?: readonly ProposedTimelineBar[];
}

/** The timeline with its toolbar, the conflict marker notice and the popover of the selected bar. */
export function ScheduleTimeline({
  view,
  nowMs,
  onMove,
  viewportRef,
  activeDrag = null,
  dragPreview = null,
  onStartPlacementDrag = null,
  consumeSuppressClick,
  dropError = null,
  onDismissDropError,
  proposedBars = [],
  ...rangeActions
}: ScheduleTimelineProps) {
  const { firstDay, lastDay, zoom, timeline, conflictedPlacements, selectedPlacementId, resourceTypeId, onlyConflicted, renderConflictLink } = view;
  // Null until the conflict list has loaded: a list that is loading or failed is unknown, not empty.
  const conflictsByPlacement: ReadonlyMap<number, readonly RuleViolation[]> | null =
    conflictedPlacements.data === undefined ? null : new Map(conflictedPlacements.data.map((conflict) => [conflict.placementId, conflict.violations]));
  // Without a loaded list no bar is marked, and the notice above the chart says why.
  const conflictedPlacementIds: ReadonlySet<number> = new Set(conflictsByPlacement?.keys());

  return (
    <>
      <h2>Timeline</h2>
      <TimelineToolbar
        firstDay={firstDay}
        lastDay={lastDay}
        zoom={zoom}
        resourceTypes={timeline.data?.resourceTypes ?? []}
        resourceTypeId={resourceTypeId}
        conflictCount={conflictedPlacements.data?.length ?? null}
        onlyConflicted={onlyConflicted}
        onResourceType={view.setResourceTypeId}
        onOnlyConflicted={view.setOnlyConflicted}
        {...rangeActions}
      />
      {conflictsByPlacement === null &&
        (conflictedPlacements.isError ? (
          <p className="problem" role="alert">
            The conflict markers could not be loaded, so no bar is marked as conflicted.
          </p>
        ) : (
          <p className="page-message" role="status">
            Loading the conflict markers…
          </p>
        ))}
      {dropError !== null && (
        <div className="problem drag-drop-error" role="alert">
          <div className="drag-drop-error-header">
            <p>
              <strong>Could not place {dropError.label}:</strong> {dropError.problem.detail}
            </p>
            {onDismissDropError !== undefined && (
              <button type="button" onClick={onDismissDropError}>
                Dismiss
              </button>
            )}
          </div>
          <ViolationList violations={dropError.problem.violations} renderConflictLink={renderConflictLink} />
        </div>
      )}
      <QueryResult query={timeline}>
        {(loadedTimeline) => {
          const shownTimeline = timelineShownBy(loadedTimeline, resourceTypeId, onlyConflicted && conflictsByPlacement !== null ? conflictedPlacementIds : null);
          // A selected placement that the shown range or the filters no longer draw has no popover.
          const selectedBar = barsOf(shownTimeline).find((bar) => bar.placement.placementId === selectedPlacementId);
          return (
            <>
              {selectedBar !== undefined && (
                <div className="schedule-drawer schedule-drawer-inspect">
                  <LotPopover
                    bar={selectedBar}
                    violations={conflictsByPlacement === null ? null : (conflictsByPlacement.get(selectedBar.placement.placementId) ?? NO_VIOLATIONS)}
                    renderConflictLink={renderConflictLink}
                    onMove={
                      onMove === null
                        ? null
                        : () => {
                            onMove(placementTargetOf(selectedBar.placement, selectedBar.resource.id));
                          }
                    }
                    onClose={() => {
                      view.setSelectedPlacementId(null);
                    }}
                  />
                </div>
              )}
              <TimelineChart
                timeline={shownTimeline}
                firstDay={firstDay}
                zoom={zoom}
                nowMs={nowMs}
                conflictedPlacementIds={conflictedPlacementIds}
                selectedPlacementId={selectedPlacementId}
                onSelect={view.setSelectedPlacementId}
                viewportRef={viewportRef}
                activeDrag={activeDrag}
                dragPreview={dragPreview}
                onStartPlacementDrag={onStartPlacementDrag}
                consumeSuppressClick={consumeSuppressClick}
                proposedBars={proposedBars}
              />
            </>
          );
        }}
      </QueryResult>
    </>
  );
}

// The toolbar's filters, applied once: the chart draws the result and the popover opens only on a bar in
// it. A null resource type shows every type; null placement ids show every bar.
function timelineShownBy(timeline: TimelineResponse, resourceTypeId: number | null, onlyPlacementIds: ReadonlySet<number> | null): TimelineResponse {
  return {
    ...timeline,
    resourceTypes: timeline.resourceTypes
      .filter((resourceType) => resourceTypeId === null || resourceType.id === resourceTypeId)
      .map((resourceType) => ({
        ...resourceType,
        resources: resourceType.resources.map((resource) => ({
          ...resource,
          placements: resource.placements.filter((placement) => onlyPlacementIds === null || onlyPlacementIds.has(placement.placementId)),
        })),
      })),
  };
}
