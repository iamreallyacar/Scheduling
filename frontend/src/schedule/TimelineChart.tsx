import type { PointerEvent as ReactPointerEvent, RefObject } from 'react';
import type { PlacementPreviewResponse, TimelinePlacementResponse, TimelineResourceResponse, TimelineResponse } from '../api/generated';
import { DISPLAY_LOCALE, formatPlantTime, plantLocalToUtc } from '../calendar/plantClock';
import { usePlantTimeZone } from '../calendar/plantTimeZone';
import { MachineStatusPill } from '../machines/MachineStatusPill';
import { UNAVAILABILITY_KIND_LABELS } from '../machines/machineValues';
import { addDays, DAYS_SHOWN, type TimelineZoom } from './timelineRange';
import type { ActiveDragState } from './useTimelineDrag';

/** A placement that is not stored yet, drawn apart from the stored ones. */
export interface ProposedTimelineBar {
  lotId: number;
  resourceId: number;
  label: string;
  plannedStart: string;
  plannedEnd: string;
}

interface TimelineChartProps {
  timeline: TimelineResponse;
  firstDay: string;
  zoom: TimelineZoom;
  nowMs: number;
  /** The placements drawn as conflicted. */
  conflictedPlacementIds: ReadonlySet<number>;
  selectedPlacementId: number | null;
  /** Null draws the bars without a way to select them, as in a preview. */
  onSelect: ((placementId: number) => void) | null;
  /** Drawn on the machine rows they name; the schedule page has none. */
  proposedBars?: readonly ProposedTimelineBar[];
  /** Optional ref to the scrollable viewport for drag-and-drop hit-testing and edge auto-scrolling. */
  viewportRef?: RefObject<HTMLDivElement | null> | undefined;
  /** Active drag state when the planner is dragging a placement or unscheduled lot. */
  activeDrag?: ActiveDragState | null | undefined;
  /** Server-evaluated preview for the current drag target slot, when available. */
  dragPreview?: PlacementPreviewResponse | null | undefined;
  /** Starts dragging an unstarted placement bar; null for Viewers or read-only previews. */
  onStartPlacementDrag?: ((event: ReactPointerEvent<HTMLElement>, placement: TimelinePlacementResponse, resourceId: number, grabOffsetMs: number) => void) | null | undefined;
  /** Suppresses the click event immediately following a completed drag. */
  consumeSuppressClick?: (() => boolean) | undefined;
}

interface ShownRange {
  startMs: number;
  endMs: number;
}

const HOURS_BETWEEN_DAY_TICKS = 6;

// Read-only timeline: what the API returns, drawn on the shown range. The
// chart decides no rule and filters nothing; it draws every machine and bar it is given, so
// the caller decides what is shown.
export function TimelineChart({
  timeline,
  firstDay,
  zoom,
  nowMs,
  conflictedPlacementIds,
  selectedPlacementId,
  onSelect,
  proposedBars = [],
  viewportRef,
  activeDrag = null,
  dragPreview = null,
  onStartPlacementDrag = null,
  consumeSuppressClick,
}: TimelineChartProps) {
  const timeZone = usePlantTimeZone();
  const range: ShownRange = { startMs: Date.parse(timeline.start), endMs: Date.parse(timeline.end) };
  const nowIsShown = range.startMs <= nowMs && nowMs < range.endMs;
  const serverR4Utc =
    dragPreview?.violations.find((violation) => violation.rule === 'R4' && violation.earliestAllowedStart !== null)?.earliestAllowedStart ??
    null;
  const clientR4Utc = activeDrag?.item.earliestAllowedStartUtc ?? null;
  const r4BoundaryUtc =
    serverR4Utc !== null && (clientR4Utc === null || Date.parse(serverR4Utc) > Date.parse(clientR4Utc))
      ? serverR4Utc
      : clientR4Utc;
  const r4BoundaryMs = r4BoundaryUtc !== null ? Date.parse(r4BoundaryUtc) : null;
  const r4IsShown = r4BoundaryMs !== null && range.startMs <= r4BoundaryMs && r4BoundaryMs < range.endMs;

  return (
    <div ref={viewportRef} className={activeDrag !== null ? 'timeline-viewport timeline-viewport-dragging' : 'timeline-viewport'}>
      <table aria-label="Timeline" className="timeline" data-zoom={zoom}>
      <thead>
        <tr>
          <th scope="col">Machine</th>
          <th scope="col">Status</th>
          <th scope="col" className="timeline-scale-cell">
            <div className="timeline-scale">
              {ticksOf(firstDay, zoom, timeZone).map((tick) => (
                <span key={tick.local} className="timeline-tick" style={{ left: spanStyle(range, Date.parse(tick.utc), range.endMs).left }}>
                  {tick.label}
                </span>
              ))}
              {nowIsShown && <div role="separator" aria-label="Now" className="timeline-now" style={{ left: spanStyle(range, nowMs, range.endMs).left }} />}
              {r4IsShown && (
                <div
                  role="separator"
                  aria-label="Earliest allowed start (R4)"
                  className="timeline-r4-boundary timeline-r4-header"
                  style={{ left: spanStyle(range, r4BoundaryMs, range.endMs).left }}
                />
              )}
            </div>
          </th>
        </tr>
      </thead>
      {timeline.resourceTypes.map((resourceType) => (
        <tbody key={resourceType.id}>
          <tr>
            <th scope="rowgroup" colSpan={3} className="timeline-group">
              <span className="timeline-group-label">{resourceType.name}</span>
            </th>
          </tr>
          {resourceType.resources.map((resource) => (
            <MachineRow
              key={resource.id}
              resource={resource}
              resourceTypeId={resourceType.id}
              range={range}
              nowLineMs={nowIsShown ? nowMs : null}
              r4BoundaryMs={r4IsShown ? r4BoundaryMs : null}
              conflictedPlacementIds={conflictedPlacementIds}
              selectedPlacementId={selectedPlacementId}
              onSelect={onSelect}
              proposedBars={proposedBars.filter((bar) => bar.resourceId === resource.id)}
              activeDrag={activeDrag}
              dragPreview={dragPreview}
              onStartPlacementDrag={onStartPlacementDrag}
              consumeSuppressClick={consumeSuppressClick}
            />
          ))}
        </tbody>
      ))}
      </table>
    </div>
  );
}

interface MachineRowProps {
  resource: TimelineResourceResponse;
  resourceTypeId: number;
  range: ShownRange;
  nowLineMs: number | null;
  r4BoundaryMs: number | null;
  conflictedPlacementIds: ReadonlySet<number>;
  selectedPlacementId: number | null;
  onSelect: ((placementId: number) => void) | null;
  proposedBars: readonly ProposedTimelineBar[];
  activeDrag: ActiveDragState | null;
  dragPreview: PlacementPreviewResponse | null;
  onStartPlacementDrag: ((event: ReactPointerEvent<HTMLElement>, placement: TimelinePlacementResponse, resourceId: number, grabOffsetMs: number) => void) | null;
  consumeSuppressClick: (() => boolean) | undefined;
}

function MachineRow({
  resource,
  resourceTypeId,
  range,
  nowLineMs,
  r4BoundaryMs,
  conflictedPlacementIds,
  selectedPlacementId,
  onSelect,
  proposedBars,
  activeDrag,
  dragPreview,
  onStartPlacementDrag,
  consumeSuppressClick,
}: MachineRowProps) {
  const timeZone = usePlantTimeZone();
  const isDragging = activeDrag !== null;
  const isEligibleRow = isDragging && resourceTypeId === activeDrag.item.resourceTypeId && resource.isActive;
  const isDropTarget = isDragging && activeDrag.targetResourceId === resource.id;
  const matchedPreview =
    isDropTarget &&
    dragPreview !== null &&
    dragPreview.lotId === activeDrag.item.lotId &&
    dragPreview.resourceId === resource.id &&
    activeDrag.snappedStartUtc !== null &&
    Date.parse(dragPreview.plannedStart) === Date.parse(activeDrag.snappedStartUtc)
      ? dragPreview
      : null;
  const ghostEndUtc = matchedPreview?.plannedEnd ?? activeDrag?.ghostEndUtc ?? null;
  const ghostBar =
    isDropTarget && activeDrag.snappedStartUtc !== null && ghostEndUtc !== null
      ? {
          label: `${activeDrag.item.label} · ${formatPlantTime(activeDrag.snappedStartUtc, timeZone)}`,
          startMs: Date.parse(activeDrag.snappedStartUtc),
          endMs: Date.parse(ghostEndUtc),
          status: matchedPreview === null ? 'pending' : matchedPreview.isValid ? 'valid' : 'invalid',
        }
      : null;

  const rowClassName = [
    isDropTarget ? 'timeline-row-drop-target' : null,
    isDragging ? (isEligibleRow ? 'timeline-row-eligible' : 'timeline-row-ineligible') : null,
  ]
    .filter(Boolean)
    .join(' ');

  return (
    <tr className={rowClassName || undefined} data-drag-eligible={isDragging ? (isEligibleRow ? 'true' : 'false') : undefined}>
      <th scope="row">{resource.isActive ? resource.name : `${resource.name} (inactive)`}</th>
      <td>
        <MachineStatusPill status={resource.status} />
      </td>
      <td className="timeline-lane-cell">
        <div className="timeline-lane" data-resource-id={resource.id}>
          {nonWorkingSpans(resource, range).map(([startMs, endMs]) => (
            <div key={startMs} title="Non-working time" className="timeline-off" style={spanStyle(range, startMs, endMs)} />
          ))}
          {resource.unavailabilities.map((unavailability) => (
            <div
              key={unavailability.id}
              className={`timeline-unavailability timeline-${unavailability.kind.toLowerCase()}`}
              style={spanStyle(range, Date.parse(unavailability.start), unavailability.end === null ? range.endMs : Date.parse(unavailability.end))}
              title={unavailability.reason ?? undefined}
            >
              {UNAVAILABILITY_KIND_LABELS[unavailability.kind]}
              {unavailability.end === null && ', no end'}
            </div>
          ))}
          {nowLineMs !== null && <div aria-hidden="true" className="timeline-now" style={{ left: spanStyle(range, nowLineMs, range.endMs).left }} />}
          {r4BoundaryMs !== null && (
            <div aria-hidden="true" className="timeline-r4-boundary" style={{ left: spanStyle(range, r4BoundaryMs, range.endMs).left }} />
          )}
          {resource.placements.map((placement) => {
            const isConflicted = conflictedPlacementIds.has(placement.placementId);
            const isDraggable = onStartPlacementDrag !== null && placement.actions.canChangePlacement;
            const isBeingDragged = activeDrag?.item.source === 'placement' && activeDrag.item.placementId === placement.placementId;
            const barClassNames = [
              'timeline-bar',
              isConflicted ? 'timeline-conflicted' : null,
              isDraggable ? 'timeline-bar-draggable' : null,
              isBeingDragged ? 'timeline-bar-dragging' : null,
            ]
              .filter(Boolean)
              .join(' ');
            const barProps = {
              className: barClassNames,
              style: spanStyle(range, Date.parse(placement.plannedStart), Date.parse(placement.plannedEnd)),
              title: `${formatPlantTime(placement.plannedStart, timeZone)} - ${formatPlantTime(placement.plannedEnd, timeZone)}`,
            };
            const barLabel = `${placement.orderNo}/L${String(placement.lotNo)}`;
            const barContent = (
              <>
                {isConflicted && (
                  <>
                    <span className="conflict-mark">!</span>{' '}
                  </>
                )}
                {barLabel}
              </>
            );
            return onSelect === null ? (
              <span key={placement.placementId} {...barProps}>
                {barContent}
              </span>
            ) : (
              <button
                key={placement.placementId}
                type="button"
                {...barProps}
                data-draggable={isDraggable ? 'true' : 'false'}
                aria-pressed={placement.placementId === selectedPlacementId}
                onPointerDown={
                  isDraggable
                    ? (event) => {
                        const laneEl = event.currentTarget.closest<HTMLElement>('.timeline-lane');
                        let grabOffsetMs = 0;
                        if (laneEl !== null) {
                          const laneRect = laneEl.getBoundingClientRect();
                          if (laneRect.width > 0) {
                            const pointerMs = range.startMs + ((event.clientX - laneRect.left) / laneRect.width) * (range.endMs - range.startMs);
                            grabOffsetMs = Math.max(0, pointerMs - Date.parse(placement.plannedStart));
                          }
                        }
                        onStartPlacementDrag(event, placement, resource.id, grabOffsetMs);
                      }
                    : undefined
                }
                onClick={() => {
                  if (consumeSuppressClick?.() === true) {
                    return;
                  }
                  onSelect(placement.placementId);
                }}
              >
                {barContent}
              </button>
            );
          })}
          {ghostBar !== null && (
            <span
              className={`timeline-bar timeline-bar-ghost${ghostBar.status === 'valid' ? ' timeline-bar-ghost-valid' : ghostBar.status === 'invalid' ? ' timeline-bar-ghost-invalid' : ''}`}
              data-preview-status={ghostBar.status}
              aria-hidden="true"
              style={spanStyle(range, ghostBar.startMs, ghostBar.endMs)}
            >
              {ghostBar.label}
            </span>
          )}
          {proposedBars.map((bar) => (
            <span
              key={bar.lotId}
              className="timeline-bar timeline-proposed"
              style={spanStyle(range, Date.parse(bar.plannedStart), Date.parse(bar.plannedEnd))}
              title={`${formatPlantTime(bar.plannedStart, timeZone)} - ${formatPlantTime(bar.plannedEnd, timeZone)}`}
            >
              {`${bar.label} (proposed)`}
            </span>
          ))}
        </div>
      </td>
    </tr>
  );
}

// The left edge and width of a span as shares of the shown range, cut at its edges.
function spanStyle(range: ShownRange, startMs: number, endMs: number): { left: string; width: string } {
  const length = range.endMs - range.startMs;
  const shownStart = Math.max(startMs, range.startMs);
  const shownEnd = Math.min(endMs, range.endMs);
  return { left: percentOf((shownStart - range.startMs) / length), width: percentOf((shownEnd - shownStart) / length) };
}

function percentOf(share: number): string {
  return `${(share * 100).toFixed(3)}%`;
}

// The time between the working periods the API returns, which are ordered and do not overlap.
function nonWorkingSpans(resource: TimelineResourceResponse, range: ShownRange): [number, number][] {
  const spans: [number, number][] = [];
  let workedUntil = range.startMs;
  for (const period of resource.workingPeriods) {
    const periodStart = Date.parse(period.start);
    if (periodStart > workedUntil) {
      spans.push([workedUntil, periodStart]);
    }
    workedUntil = Math.max(workedUntil, Date.parse(period.end));
  }
  if (workedUntil < range.endMs) {
    spans.push([workedUntil, range.endMs]);
  }
  return spans;
}

// One tick a day for two weeks, and every few hours for one day, at their instants on the plant clock.
function ticksOf(firstDay: string, zoom: TimelineZoom, timeZone: string): { local: string; utc: string; label: string }[] {
  if (zoom === 'two-weeks') {
    return Array.from({ length: DAYS_SHOWN[zoom] }, (_, dayOffset) => addDays(firstDay, dayOffset)).map((day) => {
      const local = `${day}T00:00`;
      const utc = plantLocalToUtc(local, timeZone);
      return { local, utc, label: new Intl.DateTimeFormat(DISPLAY_LOCALE, { timeZone, weekday: 'short', day: 'numeric' }).format(new Date(utc)) };
    });
  }
  return Array.from({ length: 24 / HOURS_BETWEEN_DAY_TICKS }, (_, tickIndex) => {
    const hour = String(tickIndex * HOURS_BETWEEN_DAY_TICKS).padStart(2, '0');
    const local = `${firstDay}T${hour}:00`;
    return { local, utc: plantLocalToUtc(local, timeZone), label: `${hour}:00` };
  });
}
