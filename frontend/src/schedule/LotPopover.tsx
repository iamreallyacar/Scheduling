import { Link } from 'react-router';
import type { RuleViolation } from '../api/problem';
import { LOT_STATUS_LABELS, LOT_STATUS_TONES, STARTED_LOT_NOTE } from '../orders/orderValues';
import { StatusPill } from '../shell/StatusPill';
import { formatPlantTime } from '../calendar/plantClock';
import { usePlantTimeZone } from '../calendar/plantTimeZone';
import { lotTitle } from './lotTitle';
import type { TimelineBar } from './timelineBars';
import { ViolationList, type ConflictLinkRenderer } from './ViolationList';

interface LotPopoverProps {
  bar: TimelineBar;
  /** The violations the conflict list holds for the placement, empty when it holds none; null until the list has loaded. */
  violations: readonly RuleViolation[] | null;
  renderConflictLink: ConflictLinkRenderer;
  /** Opens the placement form; null when the user cannot plan. */
  onMove: (() => void) | null;
  onClose: () => void;
}

/** A bar's lot as the API returns it. Removal goes through the placement form. */
export function LotPopover({ bar, violations, renderConflictLink, onMove, onClose }: LotPopoverProps) {
  const timeZone = usePlantTimeZone();
  const { placement, resource } = bar;
  const title = lotTitle(placement);
  return (
    <section role="dialog" aria-label={title} className="panel timeline-popover">
      <div className="popover-heading">
        <h3>{title}</h3>
        <button type="button" aria-label="Close" onClick={onClose}>
          x
        </button>
      </div>
      <dl className="popover-facts">
        <dt>Product</dt>
        <dd>{`${placement.product.code} ${placement.product.name}`}</dd>
        <dt>Quantity</dt>
        <dd>{placement.quantity}</dd>
        <dt>Machine</dt>
        <dd>{resource.name}</dd>
        <dt>Planned</dt>
        <dd>{`${formatPlantTime(placement.plannedStart, timeZone)} - ${formatPlantTime(placement.plannedEnd, timeZone)}`}</dd>
        <dt>Status</dt>
        <dd>
          <StatusPill tone={placement.orderIsLate ? 'danger' : LOT_STATUS_TONES[placement.status]}>
            {`${LOT_STATUS_LABELS[placement.status]}, order ${placement.orderIsLate ? 'late' : 'on time'}`}
          </StatusPill>
        </dd>
      </dl>
      {violations === null ? (
        <p className="page-message">The broken rules are not known until the conflict list has loaded.</p>
      ) : (
        <ViolationList violations={violations} renderConflictLink={renderConflictLink} />
      )}
      <div className="form-actions">
        {onMove !== null &&
          (placement.actions.canChangePlacement ? (
            <button type="button" onClick={onMove}>
              Move...
            </button>
          ) : (
            <p>{STARTED_LOT_NOTE}</p>
          ))}
        <Link to={`/orders/${String(placement.orderId)}`}>Open order</Link>
      </div>
    </section>
  );
}
