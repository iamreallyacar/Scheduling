import { Outlet } from 'react-router';

type PageWidth = 'standard' | 'wide';

interface PageFrameProps {
  width?: PageWidth;
}

/** Hybrid responsive container: centered bounded width for standard views, fluid full width for wide canvases. */
export function PageFrame({ width = 'standard' }: PageFrameProps) {
  return (
    <div className={width === 'wide' ? 'page-frame page-frame-wide' : 'page-frame'}>
      <Outlet />
    </div>
  );
}
