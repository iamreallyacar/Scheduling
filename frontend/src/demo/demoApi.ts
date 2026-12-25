import { requestApi } from '../api/request';

export type DemoClockSpeed = 'Paused' | 'RealTime' | 'Fast' | 'TimeLapse';

export interface DemoClockResponse {
  virtualNow: string;
  speed: DemoClockSpeed;
  speedMultiplier: number;
  interactionPaused: boolean;
  isRunning: boolean;
  serverTime: string;
}

export interface UpdateDemoClockRequest {
  speed?: DemoClockSpeed;
  interactionPaused?: boolean;
}

export interface DemoStatusResponse {
  enabled: boolean;
  active: boolean;
  idleTimeoutMinutes: number;
  maxSessions: number;
  expiresAt: string | null;
  clock: DemoClockResponse | null;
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
