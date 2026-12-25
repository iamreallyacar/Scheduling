import { useMutation } from '@tanstack/react-query';
import { useMemo, useRef, useState } from 'react';
import { Link, useSearchParams } from 'react-router';
import { placeLot } from '../api/generated/endpoints.gen';
import { problemOf } from '../api/problem';
import { SCHEDULE_VERSION } from '../api/scheduleVersion';
import { useSignedInUser } from '../auth/signedInUser';
import { formatPlantTime } from '../calendar/plantClock';
import { usePlantTimeZone } from '../calendar/plantTimeZone';
import { useDemoClock, useDemoInteractionPause } from '../demo/demoClockContext';
import { ConflictList } from './ConflictList';
import { PlacementForm } from './PlacementForm';
import { placementTargetOf, type PlacementTarget } from './placementTarget';
import { ScenarioSwitcherBar } from './ScenarioSwitcherBar';
import { useScheduleVersions } from './scheduleQueries';
import { ScheduleTimeline } from './ScheduleTimeline';
import { barsOf } from './timelineBars';
import type { ProposedTimelineBar } from './TimelineChart';
import { computeEarliestAllowedStartUtc } from './timelineDrag';
import { addDays, DAYS_SHOWN, firstDayHolding, isPlantDate, plantToday, type TimelineZoom } from './timelineRange';
import { UnscheduledLotQueue } from './UnscheduledLotQueue';
import { useDragPreview } from './useDragPreview';
import { useNow } from './useNow';
import { useTimelineDrag } from './useTimelineDrag';
import { useTimelineView } from './useTimelineView';

// The shown range and selected version live in the address, so they survive opening an order and coming back.
const FIRST_DAY_PARAMETER = 'from';
const ZOOM_PARAMETER = 'zoom';
const VERSION_PARAMETER = 'version';
const DAY_ZOOM = 'day';

/** The schedule of the selected version (live or scenario): the timeline, conflicted placements, and unscheduled lots. */
export function SchedulePage() {
  const [searchParams, setSearchParams] = useSearchParams();
  const versionsQuery = useScheduleVersions();
  const versionParam = searchParams.get(VERSION_PARAMETER);
  const selectedVersionId = versionParam !== null && versionParam.length > 0 ? versionParam : SCHEDULE_VERSION;
  const versions = versionsQuery.data ?? [];
  const selectedVersion = versions.find((v) => (selectedVersionId === SCHEDULE_VERSION ? v.isLive : String(v.id) === selectedVersionId));

  const selectVersion = (nextVersionId: string) => {
    const next = new URLSearchParams(searchParams);
    if (nextVersionId === SCHEDULE_VERSION) {
      next.delete(VERSION_PARAMETER);
    } else {
      next.set(VERSION_PARAMETER, nextVersionId);
    }
    setSearchParams(next);
  };

  return (
    <section aria-labelledby="schedule-heading" className="schedule-page">
      <div className="schedule-header">
        <h1 id="schedule-heading">Schedule</h1>
        {versions.length > 0 ? (
          <ScenarioSwitcherBar
            versions={versions}
            selectedVersionId={selectedVersionId}
            selectedVersion={selectedVersion}
            onSelectVersion={selectVersion}
          />
        ) : selectedVersionId === SCHEDULE_VERSION ? (
          <p className="schedule-version">Version: Live</p>
        ) : versionsQuery.isError ? (
          <p className="problem" role="alert">
            Could not load schedule versions.{' '}
            <button
              type="button"
              onClick={() => {
                void versionsQuery.refetch();
              }}
            >
              Retry
            </button>
          </p>
        ) : (
          <p className="schedule-version">Loading schedule version…</p>
        )}
      </div>
      <ScheduleOfRange versionId={selectedVersionId} />
    </section>
  );
}

function ScheduleOfRange({ versionId }: { versionId: string }) {
  const timeZone = usePlantTimeZone();
  const [searchParams, setSearchParams] = useSearchParams();
  const nowMs = useNow();
  const firstDayParameter = searchParams.get(FIRST_DAY_PARAMETER);
  const zoomParameter = searchParams.get(ZOOM_PARAMETER);
  if ((firstDayParameter !== null && !isPlantDate(firstDayParameter)) || (zoomParameter !== null && zoomParameter !== DAY_ZOOM)) {
    return (
      <p className="problem" role="alert">
        The address names no range the timeline can show. <Link to="/schedule">Show this week</Link>
      </p>
    );
  }

  const zoom: TimelineZoom = zoomParameter === DAY_ZOOM ? 'day' : 'two-weeks';
  // Without a first day the timeline shows the range that holds today.
  const firstDay = firstDayParameter ?? firstDayHolding(plantToday(timeZone, new Date(nowMs)), zoom);
  const showRange = (shownFirstDay: string, shownZoom: TimelineZoom) => {
    const next = new URLSearchParams(searchParams);
    next.set(FIRST_DAY_PARAMETER, shownFirstDay);
    if (shownZoom === 'day') {
      next.set(ZOOM_PARAMETER, DAY_ZOOM);
    } else {
      next.delete(ZOOM_PARAMETER);
    }
    setSearchParams(next);
  };

  return (
    <ScheduleContent
      key={versionId}
      versionId={versionId}
      nowMs={nowMs}
      firstDay={firstDay}
      zoom={zoom}
      onPrevious={() => {
        showRange(addDays(firstDay, -DAYS_SHOWN[zoom]), zoom);
      }}
      onToday={() => {
        showRange(firstDayHolding(plantToday(timeZone, new Date(nowMs)), zoom), zoom);
      }}
      onNext={() => {
        showRange(addDays(firstDay, DAYS_SHOWN[zoom]), zoom);
      }}
      onZoom={(shownZoom) => {
        showRange(firstDay, shownZoom);
      }}
    />
  );
}

interface ScheduleContentProps {
  versionId: string;
  nowMs: number;
  firstDay: string;
  zoom: TimelineZoom;
  onPrevious: () => void;
  onToday: () => void;
  onNext: () => void;
  onZoom: (zoom: TimelineZoom) => void;
}

function ScheduleContent({ versionId, nowMs, firstDay, zoom, ...rangeActions }: ScheduleContentProps) {
  const { canPlan } = useSignedInUser();
  const timeZone = usePlantTimeZone();
  const viewportRef = useRef<HTMLDivElement | null>(null);
  const [lotInForm, setLotInForm] = useState<PlacementTarget | null>(null);
  const [failedDropLabel, setFailedDropLabel] = useState<string | null>(null);
  const timelineView = useTimelineView(
    firstDay,
    zoom,
    () => {
      setLotInForm(null);
    },
    versionId,
  );
  const [queueHidden, setQueueHidden] = useState(false);

  const dropMutation = useMutation({
    mutationFn: ({ lotId, resourceId, plannedStart }: { lotId: number; resourceId: number; plannedStart: string }) =>
      placeLot(versionId, lotId, { resourceId, plannedStart }),
    onSuccess: () => {
      setFailedDropLabel(null);
    },
  });

  const timelineRange =
    timelineView.timeline.data !== undefined
      ? { startMs: Date.parse(timelineView.timeline.data.start), endMs: Date.parse(timelineView.timeline.data.end) }
      : null;

  const { activeDrag, beginDrag, consumeSuppressClick } = useTimelineDrag({
    enabled: canPlan,
    timeZone,
    range: timelineRange,
    viewportRef,
    onDragStart: () => {
      dropMutation.reset();
      setFailedDropLabel(null);
    },
    onDrop: ({ item, resourceId, plannedStart }) => {
      setFailedDropLabel(item.label);
      dropMutation.mutate({ lotId: item.lotId, resourceId, plannedStart });
    },
  });

  const { preview: dragPreview, previewError: dragPreviewError } = useDragPreview(versionId, activeDrag);

  const { pendingRushOrder, focusedLotId, clearFocusLot } = useDemoClock();
  const isLiveVersion = versionId === SCHEDULE_VERSION;
  const rushProposedBars = useMemo<readonly ProposedTimelineBar[]>(() => {
    if (!isLiveVersion || pendingRushOrder === null) {
      return [];
    }
    return pendingRushOrder.lots.map((lot) => ({
      lotId: lot.lotId,
      resourceId: lot.resource.id,
      plannedStart: lot.plannedStart,
      plannedEnd: lot.plannedEnd,
      label: `${pendingRushOrder.orderNo}/L${String(lot.lotNo)}`,
    }));
  }, [isLiveVersion, pendingRushOrder]);

  const focusedTarget = useMemo<PlacementTarget | null>(() => {
    if (!canPlan || focusedLotId === null || timelineView.timeline.data === undefined) {
      return null;
    }
    const bar = barsOf(timelineView.timeline.data).find((b) => b.placement.lotId === focusedLotId);
    if (!bar?.placement.actions.canChangePlacement) {
      return null;
    }
    return placementTargetOf(bar.placement, bar.resource.id);
  }, [canPlan, focusedLotId, timelineView.timeline.data]);
  const activeLotInForm = lotInForm ?? focusedTarget;

  // Automatically pause the virtual factory clock while dragging or editing a placement in the drawer.
  useDemoInteractionPause(activeDrag !== null || activeLotInForm !== null || dropMutation.isPending);

  const dropProblem = problemOf(dropMutation.error);
  const dropError = dropProblem !== null && failedDropLabel !== null ? { label: failedDropLabel, problem: dropProblem } : null;

  const openForm = canPlan
    ? (target: PlacementTarget) => {
        timelineView.setSelectedPlacementId(null);
        dropMutation.reset();
        setFailedDropLabel(null);
        clearFocusLot();
        setLotInForm(target);
      }
    : null;

  return (
    <>
      {activeLotInForm !== null && (
        <div className="schedule-drawer schedule-drawer-form">
          <PlacementForm
            // A new key gives the form fresh state when another lot is chosen.
            key={activeLotInForm.lotId}
            target={activeLotInForm}
            versionId={versionId}
            renderConflictLink={timelineView.renderConflictLink}
            onClose={() => {
              setLotInForm(null);
              clearFocusLot();
            }}
          />
        </div>
      )}
      <ScheduleTimeline
        view={timelineView}
        nowMs={nowMs}
        onMove={openForm}
        viewportRef={viewportRef}
        activeDrag={activeDrag}
        dragPreview={dragPreview}
        onStartPlacementDrag={
          canPlan
            ? (event, placement, resourceId, grabOffsetMs) => {
                beginDrag(
                  event,
                  {
                    source: 'placement',
                    lotId: placement.lotId,
                    placementId: placement.placementId,
                    label: `${placement.orderNo}/L${String(placement.lotNo)}`,
                    durationMinutes: placement.durationMinutes,
                    resourceTypeId: placement.resourceType.id,
                    earliestAllowedStartUtc: placement.earliestAllowedStart ?? null,
                    originalResourceId: resourceId,
                    originalPlannedStart: placement.plannedStart,
                    originalPlannedEnd: placement.plannedEnd,
                  },
                  grabOffsetMs,
                );
              }
            : null
        }
        consumeSuppressClick={consumeSuppressClick}
        dropError={dropError}
        onDismissDropError={() => {
          dropMutation.reset();
          setFailedDropLabel(null);
        }}
        proposedBars={rushProposedBars}
        {...rangeActions}
      />
      {activeDrag !== null && activeDrag.targetResourceId === null && (
        <div className="drag-cursor-badge" aria-hidden="true" style={{ left: activeDrag.clientX + 12, top: activeDrag.clientY + 12 }}>
          {activeDrag.item.label}
        </div>
      )}
      {activeDrag?.targetResourceId != null && activeDrag.snappedStartUtc !== null && (
        <div
          className={`drag-preview-tooltip${dragPreview !== null ? (dragPreview.isValid ? ' drag-preview-tooltip-valid' : ' drag-preview-tooltip-invalid') : ''}`}
          role="status"
          aria-live="polite"
          style={{ left: activeDrag.clientX + 14, top: activeDrag.clientY + 14 }}
        >
          <div className="drag-preview-tooltip-header">
            <strong>{activeDrag.item.label}</strong>
            <span>
              {formatPlantTime(activeDrag.snappedStartUtc, timeZone)}
              {dragPreview?.plannedEnd != null ? ` → ${formatPlantTime(dragPreview.plannedEnd, timeZone)}` : ''}
            </span>
          </div>
          {dragPreview !== null ? (
            dragPreview.isValid ? (
              <p className="drag-preview-status-valid">Valid slot</p>
            ) : (
              <ul className="drag-preview-violations">
                {dragPreview.violations.map((violation, index) => (
                  <li key={`${violation.rule}-${violation.code}-${String(index)}`}>
                    <strong>{violation.rule}:</strong> {violation.detail}
                  </li>
                ))}
              </ul>
            )
          ) : dragPreviewError ? (
            <p className="drag-preview-violations">Preview unavailable</p>
          ) : null}
        </div>
      )}
      <div className="schedule-lower">
        <div className="schedule-section">
          <ConflictList versionId={versionId} onMove={openForm} renderConflictLink={timelineView.renderConflictLink} />
        </div>
        <div className="schedule-section">
          <div className="schedule-queue-controls">
            <button
              type="button"
              className="queue-toggle"
              onClick={() => {
                setQueueHidden(!queueHidden);
              }}
            >
              {queueHidden ? 'Show queue' : 'Hide queue'}
            </button>
          </div>
          {!queueHidden && (
            <UnscheduledLotQueue
              versionId={versionId}
              onPlace={openForm}
              onStartDrag={
                canPlan
                  ? (event, lot) => {
                      const loadedPlacements = timelineView.timeline.data !== undefined ? barsOf(timelineView.timeline.data).map((bar) => bar.placement) : [];
                      beginDrag(event, {
                        source: 'unscheduled',
                        lotId: lot.id,
                        placementId: null,
                        label: `${lot.orderNo}/L${String(lot.lotNo)}`,
                        durationMinutes: lot.durationMinutes,
                        resourceTypeId: lot.resourceType.id,
                        earliestAllowedStartUtc: computeEarliestAllowedStartUtc(lot.orderId, lot.predecessors, loadedPlacements),
                        originalResourceId: null,
                        originalPlannedStart: null,
                        originalPlannedEnd: null,
                      });
                    }
                  : null
              }
              draggingLotId={activeDrag?.item.source === 'unscheduled' ? activeDrag.item.lotId : null}
            />
          )}
        </div>
      </div>
    </>
  );
}
