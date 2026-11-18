import type { Step } from '../lib/api/workflows'
import { navigate } from '../lib/router'

/** Steps handed to the workflow editor (a schedule's one-off workflow, opened from Schedules). */
let seed: { name: string; steps: Step[] } | null = null

export function openInEditor(name: string, steps: Step[]) {
  seed = { name, steps }
  navigate('/system/workflows/new')
}

export const peekSeed = () => seed
export const clearSeed = () => { seed = null }
