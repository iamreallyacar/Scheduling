import { useQuery } from '@tanstack/react-query';
import { getDemoStatus } from '../api/generated/endpoints.gen';
import { queryKeys } from '../api/queryKeys';

export function useDemoStatus() {
  return useQuery({
    queryKey: queryKeys.demoStatus,
    queryFn: getDemoStatus,
    staleTime: 60_000,
  });
}
