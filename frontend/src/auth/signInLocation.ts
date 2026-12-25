export const SIGN_IN_PATH = '/sign-in';

const DEMO_AUTO_START_SUPPRESSED_KEY = 'tire-scheduler.demo-auto-start-suppressed';
let demoAutoStartSuppressedFallback = false;

export function suppressDemoAutoStart(): void {
  demoAutoStartSuppressedFallback = true;
  try {
    sessionStorage.setItem(DEMO_AUTO_START_SUPPRESSED_KEY, '1');
  } catch {
    // Ignore storage errors in restricted contexts.
  }
}

export function clearDemoAutoStartSuppression(): void {
  demoAutoStartSuppressedFallback = false;
  try {
    sessionStorage.removeItem(DEMO_AUTO_START_SUPPRESSED_KEY);
  } catch {
    // Ignore storage errors in restricted contexts.
  }
}

export function isDemoAutoStartSuppressed(): boolean {
  try {
    return sessionStorage.getItem(DEMO_AUTO_START_SUPPRESSED_KEY) === '1' || demoAutoStartSuppressedFallback;
  } catch {
    return demoAutoStartSuppressedFallback;
  }
}

/** Router state passed to the sign-in page: where to go after signing in. */
export interface SignInLocationState {
  returnTo: string;
}

export function returnPathFrom(locationState: unknown): string {
  if (typeof locationState === 'object' && locationState !== null && 'returnTo' in locationState && typeof locationState.returnTo === 'string') {
    return locationState.returnTo;
  }
  return '/';
}
