import { requestApi } from '../api/request';

export interface DemoStatusResponse {
  enabled: boolean;
  active: boolean;
  idleTimeoutMinutes: number;
  maxSessions: number;
  expiresAt: string | null;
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
