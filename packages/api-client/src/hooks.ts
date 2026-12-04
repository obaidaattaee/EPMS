import { useInfiniteQuery, useMutation, useQuery, useQueryClient, type QueryKey, type UseQueryOptions } from '@tanstack/react-query';
import { api, ApiError, type Page } from './client';

/** Standard GET query. Errors carry the server traceId so <ScreenState kind="error"> can show it. */
export function useApiQuery<T>(key: QueryKey, path: string, options?: Omit<UseQueryOptions<T, ApiError>, 'queryKey' | 'queryFn'>) {
  return useQuery<T, ApiError>({ queryKey: key, queryFn: ({ signal }) => api.get<T>(path, signal), ...options });
}

/** Cursor-paged list: follows `nextCursor` (M00 convention `{ items, nextCursor }`). */
export function useApiList<T>(key: QueryKey, path: string, limit = 50) {
  return useInfiniteQuery<Page<T>, ApiError>({
    queryKey: [...key, limit],
    initialPageParam: null as string | null,
    queryFn: ({ pageParam, signal }) => {
      const sep = path.includes('?') ? '&' : '?';
      const cursor = pageParam ? `&cursor=${encodeURIComponent(String(pageParam))}` : '';
      return api.get<Page<T>>(`${path}${sep}limit=${limit}${cursor}`, signal);
    },
    getNextPageParam: (last) => last.nextCursor,
  });
}

export function useApiMutation<TBody, TResult>(fn: (body: TBody) => Promise<TResult>, invalidate?: QueryKey) {
  const qc = useQueryClient();
  return useMutation<TResult, ApiError, TBody>({
    mutationFn: fn,
    onSettled: () => (invalidate ? qc.invalidateQueries({ queryKey: invalidate }) : undefined),
  });
}
