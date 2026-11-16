import type { AuditEntry } from './types'

/** Red only for real problems: rejected requests and failed or refused actions — not normal intermediate states. */
export function isProblem(entry: Pick<AuditEntry, 'action' | 'result'>): boolean {
  return entry.action.endsWith('.reject') || /^(fail|error|denied|unavailable)/i.test(entry.result) || entry.action === 'pairing.deny'
}
