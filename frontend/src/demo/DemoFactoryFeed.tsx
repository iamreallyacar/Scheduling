import { useState } from 'react';
import { Link, useNavigate } from 'react-router';
import { useCalendars } from '../calendar/calendarQueries';
import { DISPLAY_LOCALE } from '../calendar/plantClock';
import type { DemoFactoryEventType } from '../api/generated';
import { useDemoClock } from './demoClockContext';

function formatEventTime(iso: string, timeZone: string): string {
  return new Intl.DateTimeFormat(DISPLAY_LOCALE, {
    timeZone,
    hour: '2-digit',
    minute: '2-digit',
    hour12: false,
  }).format(new Date(iso));
}

function badgeLabel(type: DemoFactoryEventType): string {
  switch (type) {
    case 'RushOrderInjected':
      return 'Rush Order';
    case 'RushOrderCommitted':
      return 'Scheduled';
    case 'MachineBreakdown':
      return 'Breakdown';
    case 'AutoRescheduled':
      return 'Rescheduled';
  }
}

function badgeClass(type: DemoFactoryEventType): string {
  switch (type) {
    case 'RushOrderInjected':
      return 'demo-feed-badge demo-feed-badge-rush';
    case 'RushOrderCommitted':
      return 'demo-feed-badge demo-feed-badge-ok';
    case 'MachineBreakdown':
      return 'demo-feed-badge demo-feed-badge-alert';
    case 'AutoRescheduled':
      return 'demo-feed-badge demo-feed-badge-ok';
  }
}

/**
 * Collapsible Live Factory Feed docked in the bottom-right corner while exploring a demo sandbox.
 * Narrates paced factory events with clickable links and surfaces the Interactive / Auto-pilot
 * conflict resolution prompt when a breakdown flags R3 conflicts.
 */
export function DemoFactoryFeed() {
  const [open, setOpen] = useState(true);
  const navigate = useNavigate();
  const calendars = useCalendars();
  const timeZone = calendars.data?.[0]?.timeZone ?? 'UTC';
  const {
    isDemoActive,
    events,
    pendingConflict,
    pendingRushOrder,
    isResolvingConflict,
    autoReschedule,
    fixManually,
    requestFocusLot,
  } = useDemoClock();

  if (!isDemoActive) {
    return null;
  }

  const focusLotOnSchedule = (lotId: number) => {
    requestFocusLot(lotId);
    void navigate('/schedule');
  };

  const handleFixMyself = () => {
    const firstLotId = pendingConflict?.lotIds[0];
    fixManually();
    if (firstLotId !== undefined) {
      focusLotOnSchedule(firstLotId);
    } else {
      void navigate('/schedule');
    }
  };

  return (
    <aside className="demo-feed" aria-label="Live factory feed">
      {pendingConflict !== null ? (
        <div className="demo-conflict-prompt" role="alert">
          <div className="demo-conflict-prompt-header">
            <span className="demo-feed-badge demo-feed-badge-alert">R3 Conflict</span>
            <strong>{pendingConflict.resourceName} down</strong>
          </div>
          <p className="demo-conflict-prompt-text">
            {pendingConflict.reason} · {pendingConflict.lotIds.length}{' '}
            {pendingConflict.lotIds.length === 1 ? 'unstarted lot' : 'unstarted lots'} conflicted.
          </p>
          {pendingConflict.autoPilotResolving ? (
            <p className="demo-conflict-autopilot-note">
              Auto-pilot: highlighting conflicts before auto-rescheduling…
            </p>
          ) : (
            <div className="demo-conflict-prompt-actions">
              <button
                type="button"
                className="demo-bar-button"
                disabled={isResolvingConflict}
                onClick={handleFixMyself}
              >
                Fix it myself
              </button>
              <button
                type="button"
                className="demo-bar-button demo-bar-button-primary"
                disabled={isResolvingConflict}
                onClick={() => {
                  autoReschedule();
                }}
              >
                {isResolvingConflict ? 'Rescheduling…' : 'Auto-reschedule'}
              </button>
            </div>
          )}
        </div>
      ) : null}

      <div className="demo-feed-panel">
        <button
          type="button"
          className="demo-feed-toggle"
          aria-expanded={open}
          onClick={() => {
            setOpen((prev) => !prev);
          }}
        >
          <span className="demo-feed-title">
            Live Factory Feed
            {events.length > 0 ? <span className="demo-feed-count">{events.length}</span> : null}
          </span>
          <span className="demo-feed-chevron" aria-hidden="true">
            {open ? '▾' : '▴'}
          </span>
        </button>

        {open ? (
          <div className="demo-feed-body">
            {pendingRushOrder !== null ? (
              <div className="demo-feed-preview-note">
                Previewing ASAP slot for <strong>{pendingRushOrder.orderNo}</strong> on the timeline…
              </div>
            ) : null}
            {events.length === 0 ? (
              <p className="demo-feed-empty">
                Events appear automatically while the virtual clock is running. Try <strong>Fast</strong> mode.
              </p>
            ) : (
              <ul className="demo-feed-list">
                {events.map((ev) => (
                  <li key={ev.id} className="demo-feed-item">
                    <div className="demo-feed-item-head">
                      <span className={badgeClass(ev.type)}>{badgeLabel(ev.type)}</span>
                      <span className="demo-feed-time">{formatEventTime(ev.timestamp, timeZone)}</span>
                    </div>
                    <div className="demo-feed-item-title">{ev.title}</div>
                    <p className="demo-feed-item-msg">{ev.message}</p>
                    <div className="demo-feed-item-links">
                      {ev.orderId !== null && ev.orderId !== undefined ? (
                        <Link to={`/orders/${String(ev.orderId)}`}>View {ev.orderNo ?? 'order'}</Link>
                      ) : null}
                      {ev.resourceId !== null && ev.resourceId !== undefined ? (
                        <Link to={`/machines/${String(ev.resourceId)}`}>View {ev.resourceName ?? 'machine'}</Link>
                      ) : null}
                      {ev.lotId !== null && ev.lotId !== undefined ? (
                        <button
                          type="button"
                          className="demo-feed-link-btn"
                          onClick={() => {
                            if (ev.lotId !== null && ev.lotId !== undefined) {
                              focusLotOnSchedule(ev.lotId);
                            }
                          }}
                        >
                          Focus lot
                        </button>
                      ) : null}
                    </div>
                  </li>
                ))}
              </ul>
            )}
          </div>
        ) : null}
      </div>
    </aside>
  );
}
