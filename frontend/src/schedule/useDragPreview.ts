import { useEffect, useRef, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import type { PlacementPreviewResponse, PreviewLotPlacementData } from '../api/generated';
import { hasProblemCode, PROBLEM_CODE_AUTH_REQUIRED } from '../api/problem';
import { queryKeys } from '../api/queryKeys';
import { requestApi } from '../api/request';
import type { ActiveDragState } from './useTimelineDrag';

const DEFAULT_DEBOUNCE_MS = 120;

interface DragPreviewResult {
  preview: PlacementPreviewResponse | null;
  previewError: boolean;
}

/**
 * Debounces calls to the read-only placement-preview endpoint while dragging across candidate
 * timeline slots, aborting stale in-flight requests when the pointer moves or drag ends.
 */
export function useDragPreview(versionId: string, activeDrag: ActiveDragState | null, debounceMs = DEFAULT_DEBOUNCE_MS): DragPreviewResult {
  const queryClient = useQueryClient();
  const [preview, setPreview] = useState<PlacementPreviewResponse | null>(null);
  const [failedKey, setFailedKey] = useState<string | null>(null);
  const requestSeqRef = useRef(0);

  const lotId = activeDrag?.item.lotId ?? null;
  const resourceId = activeDrag?.targetResourceId ?? null;
  const plannedStart = activeDrag?.snappedStartUtc ?? null;
  const currentKey =
    lotId !== null && resourceId !== null && plannedStart !== null
      ? `${versionId}:${String(lotId)}:${String(resourceId)}:${plannedStart}`
      : null;

  useEffect(() => {
    const seq = ++requestSeqRef.current;

    if (lotId === null || resourceId === null || plannedStart === null || currentKey === null) {
      return;
    }

    const controller = new AbortController();
    const timer = setTimeout(() => {
      const requestData = {
        url: '/api/v1/versions/{versionId}/lots/{lotId}/placement/preview',
        path: { versionId, lotId },
        body: { resourceId, plannedStart },
      } satisfies PreviewLotPlacementData;
      void requestApi<PlacementPreviewResponse>('POST', { ...requestData, signal: controller.signal })
        .then((response) => {
          if (requestSeqRef.current === seq) {
            setPreview(response);
            setFailedKey(null);
          }
        })
        .catch((error: unknown) => {
          if (controller.signal.aborted) {
            return;
          }
          if (hasProblemCode(error, PROBLEM_CODE_AUTH_REQUIRED)) {
            queryClient.setQueryData(queryKeys.currentUser, null);
          }
          if (requestSeqRef.current === seq) {
            setPreview(null);
            setFailedKey(currentKey);
          }
        });
    }, debounceMs);

    return () => {
      clearTimeout(timer);
      controller.abort();
    };
  }, [versionId, lotId, resourceId, plannedStart, currentKey, debounceMs, queryClient]);

  const matchedPreview =
    preview !== null &&
    lotId !== null &&
    resourceId !== null &&
    plannedStart !== null &&
    preview.lotId === lotId &&
    preview.resourceId === resourceId &&
    Date.parse(preview.plannedStart) === Date.parse(plannedStart)
      ? preview
      : null;

  return { preview: matchedPreview, previewError: currentKey !== null && failedKey === currentKey };
}
