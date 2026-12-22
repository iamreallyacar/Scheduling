import { useQuery } from '@tanstack/react-query';
import type { GetEarliestSlotData, ProposeOrderAsapData } from '../api/generated';
import {
  getEarliestSlot,
  getScheduleVersionDiff,
  getTimeline,
  listConflictedPlacements,
  listScheduleVersions,
  listUnscheduledLots,
  proposeOrderAsap,
} from '../api/generated/endpoints.gen';
import { queryKeys } from '../api/queryKeys';
import { SCHEDULE_VERSION } from '../api/scheduleVersion';

export function useScheduleVersions() {
  return useQuery({ queryKey: queryKeys.scheduleVersions, queryFn: () => listScheduleVersions() });
}

export function useScenarioDiff(versionId: string, enabled: boolean) {
  return useQuery({
    queryKey: queryKeys.scenarioDiff(versionId),
    queryFn: () => getScheduleVersionDiff(versionId),
    enabled,
    staleTime: 0,
    refetchOnWindowFocus: false,
  });
}

export function useUnscheduledLots(versionId: string = SCHEDULE_VERSION) {
  return useQuery({ queryKey: queryKeys.unscheduledLots(versionId), queryFn: () => listUnscheduledLots(versionId) });
}

export function useConflictedPlacements(versionId: string = SCHEDULE_VERSION) {
  return useQuery({ queryKey: queryKeys.conflictedPlacements(versionId), queryFn: () => listConflictedPlacements(versionId) });
}

export type EarliestSlotSearch = NonNullable<GetEarliestSlotData['query']>;

// Asked only once the planner has searched (until then the search is null), with the search as it was on the
// button press, and again on every press, because a search without notBefore starts at the
// server's now. An answer is dropped as soon as no form shows it, so a form opened again never
// shows an old suggestion.
export function useEarliestSlot(lotId: number, search: EarliestSlotSearch | null, versionId: string = SCHEDULE_VERSION) {
  return useQuery({
    queryKey: queryKeys.earliestSlot(versionId, lotId, search),
    queryFn: () => getEarliestSlot(versionId, lotId, search ?? {}),
    enabled: search !== null,
    staleTime: 0,
    refetchOnWindowFocus: false,
    refetchOnReconnect: false,
    gcTime: 0,
  });
}

export type AsapProposalSearch = NonNullable<ProposeOrderAsapData['query']>;

// A read, though it is a POST, so it is a query. It is asked when the review opens
// and on [Recalculate], never on its own: the planner reviews this answer, and one from now would
// change as time passes. It is dropped as soon as no review shows it.
export function useAsapProposal(orderId: number, search: AsapProposalSearch, versionId: string = SCHEDULE_VERSION) {
  return useQuery({
    queryKey: queryKeys.asapProposal(versionId, orderId, search),
    queryFn: () => proposeOrderAsap(versionId, orderId, search),
    staleTime: Infinity,
    refetchOnWindowFocus: false,
    gcTime: 0,
  });
}

export function useTimeline(range: { from: string; to: string }, versionId: string = SCHEDULE_VERSION) {
  return useQuery({ queryKey: queryKeys.timeline(versionId, range), queryFn: () => getTimeline(versionId, range) });
}
