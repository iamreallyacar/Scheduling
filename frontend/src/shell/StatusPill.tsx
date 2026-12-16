import type { ReactNode } from 'react';

export type StatusTone = 'neutral' | 'info' | 'active' | 'success' | 'muted' | 'warning' | 'danger';

interface StatusPillProps {
  tone: StatusTone;
  children: ReactNode;
}

/** Semantic status pill; keeps plain text accessible while visually conveying status tone. */
export function StatusPill({ tone, children }: StatusPillProps) {
  return <span className={`status-pill status-${tone}`}>{children}</span>;
}
