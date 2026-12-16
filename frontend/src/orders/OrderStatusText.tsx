import type { LotStatus, OrderStatus } from '../api/generated';
import { StatusPill } from '../shell/StatusPill';
import { LOT_STATUS_LABELS, LOT_STATUS_TONES, ORDER_STATUS_LABELS, ORDER_STATUS_TONES } from './orderValues';

// Shows the status and late flag the server derived; it decides neither.
export function OrderStatusText({ status, isLate }: { status: OrderStatus; isLate: boolean }) {
  return (
    <span className="status-group">
      <StatusPill tone={ORDER_STATUS_TONES[status]}>{ORDER_STATUS_LABELS[status]}</StatusPill>
      {isLate && (
        <>
          {' '}
          <StatusPill tone="danger">Late</StatusPill>
        </>
      )}
    </span>
  );
}

/** Shows the server-derived lot status as a semantic pill. */
export function LotStatusPill({ status }: { status: LotStatus }) {
  return <StatusPill tone={LOT_STATUS_TONES[status]}>{LOT_STATUS_LABELS[status]}</StatusPill>;
}
