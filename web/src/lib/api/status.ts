import { useQuery } from '@tanstack/react-query'
import { api } from './client'

export interface Status {
  locked: boolean
  remotePaused: boolean
  keepDisplayOn: boolean
  agentVersion: string
}

export function useStatus() {
  return useQuery({
    queryKey: ['status'],
    queryFn: ({ signal }) => api.get<Status>('/status', { signal }),
  })
}
