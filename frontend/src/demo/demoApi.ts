import { requestApi } from '../api/request';

export type DemoClockSpeed = 'Paused' | 'RealTime' | 'Fast' | 'TimeLapse';

export type DemoFactoryEventType =
  | 'RushOrderInjected'
  | 'RushOrderCommitted'
  | 'MachineBreakdown'
  | 'AutoRescheduled';

export interface DemoClockResponse {
  virtualNow: string;
  speed: DemoClockSpeed;
  speedMultiplier: number;
  interactionPaused: boolean;
  eventPaused?: boolean;
  isRunning: boolean;
  serverTime: string;
}

export interface UpdateDemoClockRequest {
  speed?: DemoClockSpeed;
  interactionPaused?: boolean;
  autoPilot?: boolean;
}

export interface DemoFactoryEventResponse {
  id: number;
  type: DemoFactoryEventType;
  timestamp: string;
  title: string;
  message: string;
  orderId: number | null;
  orderNo: string | null;
  resourceId: number | null;
  resourceName: string | null;
  lotId: number | null;
  conflictCount: number;
}

export interface DemoProposalLot {
  lotId: number;
  lotNo: number;
  sequenceNo: number;
  resourceType: { id: number; name: string };
  resource: { id: number; name: string };
  plannedStart: string;
  plannedEnd: string;
  isProposed: boolean;
}

export interface DemoPendingRushOrderResponse {
  orderId: number;
  orderNo: string;
  dueDate: string;
  lots: DemoProposalLot[];
}

export interface DemoPendingConflictResponse {
  unavailabilityId: number;
  resourceId: number;
  resourceName: string;
  reason: string;
  lotIds: number[];
  autoPilotResolving: boolean;
}

export interface DemoEventsResponse {
  autoPilot: boolean;
  events: DemoFactoryEventResponse[];
  pendingRushOrder: DemoPendingRushOrderResponse | null;
  pendingConflict: DemoPendingConflictResponse | null;
}

export interface DemoStatusResponse {
  enabled: boolean;
  active: boolean;
  idleTimeoutMinutes: number;
  maxSessions: number;
  expiresAt: string | null;
  clock: DemoClockResponse | null;
  demoEvents?: DemoEventsResponse | null;
}

export function getDemoStatus(): Promise<DemoStatusResponse> {
  return requestApi<DemoStatusResponse>('GET', { url: '/api/v1/demo/status' });
}

export function startDemoSession(): Promise<DemoStatusResponse> {
  return requestApi<DemoStatusResponse>('POST', { url: '/api/v1/demo/session' });
}

export function resetDemoSession(): Promise<DemoStatusResponse> {
  return requestApi<DemoStatusResponse>('POST', { url: '/api/v1/demo/reset' });
}

export function exitDemoSession(): Promise<undefined> {
  return requestApi<undefined>('POST', { url: '/api/v1/demo/exit' });
}

export function updateDemoClock(body: UpdateDemoClockRequest): Promise<DemoStatusResponse> {
  return requestApi<DemoStatusResponse>('PUT', { url: '/api/v1/demo/clock', body });
}

export function autoRescheduleDemoConflicts(): Promise<DemoStatusResponse> {
  return requestApi<DemoStatusResponse>('POST', { url: '/api/v1/demo/conflicts/auto-reschedule' });
}

export function fixDemoConflictsManually(): Promise<DemoStatusResponse> {
  return requestApi<DemoStatusResponse>('POST', { url: '/api/v1/demo/conflicts/fix-manually' });
}
