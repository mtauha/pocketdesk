import { api } from './client'
import { withStepUp } from './auth'

/** System actions (SPEC › system). Shut down, restart and clipboard read each need Face ID. */
export const lockLaptop = () => api.post<{ ok: true }>('/system/lock', {})
export const sleepLaptop = () => api.post<{ ok: true }>('/system/sleep', {})
export const shutDownLaptop = () => withStepUp<{ ok: true }>('POST', '/system/shutdown', {})
export const restartLaptop = () => withStepUp<{ ok: true }>('POST', '/system/restart', {})
export const setKeepAwake = (on: boolean) => api.put<{ keepAwake: boolean }>('/system/keep-awake', { on })
export const readClipboard = () => withStepUp<{ text: string | null; truncated: boolean }>('POST', '/clipboard/read', {})
export const writeClipboard = (text: string) => api.put<{ ok: true }>('/clipboard', { text })
