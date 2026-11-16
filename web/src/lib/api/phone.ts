import { useQuery } from '@tanstack/react-query'
import { api } from './client'

export interface PhoneApp { id: string; name: string; sensitive: boolean; running: boolean; windows: { id: string; title: string }[] }
export interface PhoneFolder { id: string; name: string; path: string; mode: 'read' | 'read-write'; available: boolean }
export interface PhoneSystem { locked: boolean; keepAwake: boolean; capabilities: Record<string, boolean> }

// Screens load with user intent (they're opened by a tap); nothing here polls in the background.
export const useApps = () => useQuery({ queryKey: ['apps'], queryFn: ({ signal }) => api.get<PhoneApp[]>('/apps', { signal, userIntent: true }) })
export const useApp = (id: string) =>
  useQuery({ queryKey: ['apps', id], queryFn: ({ signal }) => api.get<PhoneApp>(`/apps/${encodeURIComponent(id)}`, { signal, userIntent: true }) })
export const useFolders = () => useQuery({ queryKey: ['folders'], queryFn: ({ signal }) => api.get<PhoneFolder[]>('/folders', { signal, userIntent: true }) })
export const useSystem = () => useQuery({ queryKey: ['system'], queryFn: ({ signal }) => api.get<PhoneSystem>('/system', { signal, userIntent: true }) })
