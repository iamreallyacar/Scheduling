import { useQuery } from '@tanstack/react-query';
import { queryKeys } from '../api/queryKeys';
import { getDemoStatus } from './demoApi';

export function useDemoStatus() {
  return useQuery({
    queryKey: queryKeys.demoStatus,
    queryFn: getDemoStatus,
    staleTime: 60_000,
  });
}
