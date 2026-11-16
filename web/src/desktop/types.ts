export type AppKind = 'packaged' | 'unpackaged'
export type FolderMode = 'read' | 'read-write'

export interface AppView { id: string; name: string; kind: AppKind; detail: string; sensitive: boolean; running: boolean }
export interface RunningAppView { key: string; name: string; kind: AppKind; detail: string; windows: string[]; allowed: boolean }
export interface FolderView { id: string; path: string; mode: FolderMode; exists: boolean }
export interface PhoneView { device: string | null; pairedAt: string | null; activeSessions: number }
export interface OverviewView { publicHost: string | null; owner: string | null; phone: PhoneView; remotePaused: boolean; agentVersion: string }
export interface CheckResult { id: string; title: string; status: 'pass' | 'fail' | 'unknown'; detail: string; fix: string | null }
export interface AuditEntry { timestamp: string; action: string; target: string | null; result: string; sessionId: string | null; tailscaleLogin: string | null }
export type Capabilities = Record<string, boolean>
