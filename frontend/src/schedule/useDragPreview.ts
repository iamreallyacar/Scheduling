import { useEffect, useRef, useState } from 'react';
import type { PlacementPreviewResponse } from '../api/generated';
import { previewLotPlacement } from '../api/generated/endpoints.gen';
import type { ActiveDragState } from './useTimelineDrag';

const DEFAULT_DEBOUNCE_MS = 120;

interface DragPreviewResult {
  preview: PlacementPreviewResponse | null;
}

/**
 * Debounces calls to the read-only placement-preview endpoint while dragging across candidate
 * timeline slots, ignoring any stale in-flight responses when the pointer moves or drag ends.
 */
export function useDragPreview(versionId: string, activeDrag: ActiveDragState | null, debounceMs = DEFAULT_DEBOUNCE_MS): DragPreviewResult {
  const [preview, setPreview] = useState<PlacementPreviewResponse | null>(null);
  const requestSeqRef = useRef(0);

  const lotId = activeDrag?.item.lotId ?? null;
  const resourceId = activeDrag?.targetResourceId ?? null;
  const plannedStart = activeDrag?.snappedStartUtc ?? null;

  useEffect(() => {
    const seq = ++requestSeqRef.current;

    if (lotId === null || resourceId === null || plannedStart === null) {
      return;
    }

    const timer = setTimeout(() => {
      void previewLotPlacement(versionId, lotId, { resourceId, plannedStart })
        .then((response) => {
          if (requestSeqRef.current === seq) {
            setPreview(response);
          }
        })
        .catch(() => {
          if (requestSeqRef.current === seq) {
            setPreview(null);
          }
        });
    }, debounceMs);

    return () => {
      clearTimeout(timer);
    };
  }, [versionId, lotId, resourceId, plannedStart, debounceMs]);

  const matchedPreview =
    preview !== null &&
    lotId !== null &&
    resourceId !== null &&
    plannedStart !== null &&
    preview.lotId === lotId &&
    preview.resourceId === resourceId &&
    preview.plannedStart === plannedStart
      ? preview
      : null;

  return { preview: matchedPreview };
}
