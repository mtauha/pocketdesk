import { useQuery } from '@tanstack/react-query'
import { withStepUp } from './auth'
import { api } from './client'
import type { ScheduleAction } from './schedules'

/** Workflows (SPEC › workflows, r7): steps, conditions and loops the laptop runs — saved in a library, or throwaway. */

export type ControlTest = 'exists' | 'enabled' | 'on' | 'off' | 'value-is' | 'value-has'
export interface Expect { type: string; name: string; ancestorPath: string }

export type Condition = { not?: boolean } & (
  | { kind: 'app-running'; appId: string }
  | { kind: 'control'; appId: string; expect: Expect; test: ControlTest; text?: string }
  | { kind: 'locked' }
  | { kind: 'window'; text: string }
  | { kind: 'time'; from: string; to: string }
  | { kind: 'days'; days: number[] }
  | { kind: 'last-ok' }
)

/** A single thing to do (any schedule action except a workflow). */
export type StepAction = Exclude<ScheduleAction, { kind: 'workflow' }>

export type LaterTrigger = { kind: 'delay'; seconds: number } | { kind: 'at'; time: string; daily: false }

export type Step =
  | { kind: 'do'; action: StepAction; optional?: boolean }
  | { kind: 'wait'; seconds: number }
  | { kind: 'wait-until'; when: Condition; seconds: number; optional?: boolean }
  | { kind: 'if'; when: Condition; then: Step[]; else: Step[] }
  | { kind: 'repeat'; times: number; when?: Condition; steps: Step[] }
  | { kind: 'run'; workflowId: string }
  | { kind: 'later'; trigger: LaterTrigger; steps: Step[] }
  | { kind: 'stop' }

export interface Workflow { id: string; name: string; steps: Step[]; created: string; updated: string }

export interface WorkflowRun {
  id: string
  label: string
  scheduleId: string | null
  started: string
  steps: number
  state: 'running' | 'waiting' | 'waiting-for'
  until: string | null
}

export const LIMITS = { steps: 200, depth: 8, waitSeconds: 24 * 3600, times: 1000, text: 1000, label: 80 } as const

/** The library and runs are pushed over the sync socket; these only load them when a screen opens first. */
export const useWorkflows = (enabled: boolean) =>
  useQuery({ queryKey: ['workflows'], queryFn: ({ signal }) => api.get<Workflow[]>('/workflows', { signal, userIntent: true }), enabled })
export const useRuns = (enabled: boolean) =>
  useQuery({ queryKey: ['workflow-runs'], queryFn: ({ signal }) => api.get<WorkflowRun[]>('/workflows/runs', { signal }), enabled })

/** Face ID approves exactly these steps: schedules using a saved workflow run whatever it says. */
export const saveWorkflow = (name: string, steps: Step[]) => withStepUp<Workflow>('POST', '/workflows', { name, steps })
export const updateWorkflow = (id: string, name: string, steps: Step[]) =>
  withStepUp<Workflow>('POST', `/workflows/${encodeURIComponent(id)}`, { name, steps })
export const deleteWorkflow = (id: string) => api.post<{ ok: true }>(`/workflows/${encodeURIComponent(id)}/delete`, {})
export const runWorkflow = (body: { label: string; workflowId: string } | { label: string; steps: Step[] }) =>
  withStepUp<{ runId: string }>('POST', '/workflows/run', body)
export const stopRun = (runId: string) => api.post<{ ok: true }>(`/workflows/runs/${encodeURIComponent(runId)}/stop`, {})
