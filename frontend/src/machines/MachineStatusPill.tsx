import type { ResourceStatus } from '../api/generated';
import { StatusPill, type StatusTone } from '../shell/StatusPill';
import { RESOURCE_STATUS_LABELS } from './machineValues';

const RESOURCE_STATUS_TONES: Record<ResourceStatus, StatusTone> = {
  Down: 'danger',
  Maintenance: 'warning',
  Running: 'active',
  Idle: 'neutral',
};

/** Displays the server-derived machine status as a semantic pill. */
export function MachineStatusPill({ status }: { status: ResourceStatus }) {
  return <StatusPill tone={RESOURCE_STATUS_TONES[status]}>{RESOURCE_STATUS_LABELS[status]}</StatusPill>;
}
