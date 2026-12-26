import { useEffect, useState } from 'react';
import { useDemoVirtualNowMs } from '../demo/demoClockContext';

const NOW_REFRESH_MS = 60_000;

/**
 * The current time in milliseconds: uses the smoothly interpolated virtual factory clock while
 * inside an active demo sandbox, and falls back to real wall-clock time refreshed every minute.
 */
export function useNow(): number {
  const virtualNowMs = useDemoVirtualNowMs();
  const [realNowMs, setRealNowMs] = useState(() => Date.now());
  useEffect(() => {
    if (virtualNowMs !== null) {
      return;
    }
    const timer = setInterval(() => {
      setRealNowMs(Date.now());
    }, NOW_REFRESH_MS);
    return () => {
      clearInterval(timer);
    };
  }, [virtualNowMs]);
  return virtualNowMs ?? realNowMs;
}
