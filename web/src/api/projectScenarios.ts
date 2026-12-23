import { http } from './http'

/** 场景动作：只作用于隔离仿真，不连接现场设备、不调用控制接口。 */
export type ScenarioAction = 'set' | 'wait' | 'device-offline' | 'device-online'

/** 预期结果类型。 */
export type ScenarioAssertionKind =
  | 'alarm-raised'
  | 'alarm-not-raised'
  | 'downtime-open'
  | 'counter-delta'
  | 'tag-quality'
  | 'tag-value'

export interface ScenarioStep {
  action: string
  tagId?: number | null
  deviceId?: number | null
  value?: number | null
  waitMs?: number
  quality?: string | null
}

export interface ScenarioAssertion {
  kind: string
  ruleId?: number | null
  tagId?: number | null
  lineId?: number | null
  counter?: string | null
  expected?: number | null
  state?: string | null
  quality?: string | null
}

export interface ScenarioRequest {
  name: string
  description?: string | null
  enabled: boolean
  blockPublish: boolean
  steps: ScenarioStep[]
  assertions: ScenarioAssertion[]
}

export interface ScenarioView {
  id: number
  name: string
  description: string
  enabled: boolean
  blockPublish: boolean
  steps: ScenarioStep[]
  assertions: ScenarioAssertion[]
  stepsHash: string
  updatedTs: number
  updatedBy: string
}

export interface ScenarioStepResult {
  order: number
  action: string
  detail: string
  simTs: number
}

export interface ScenarioAssertionResult {
  order: number
  kind: string
  target: string
  passed: boolean
  expected: string
  actual: string
}

export interface ScenarioRun {
  id: string
  scenarioId: number
  scenarioName: string
  configHash: string
  scenarioHash: string
  startedTs: number
  durationMs: number
  runBy: string
  passed: boolean
  totalAssertions: number
  passedAssertions: number
  failedAssertions: number
  summary: string
  steps: ScenarioStepResult[]
  assertions: ScenarioAssertionResult[]
  engine: string
}

export interface ScenarioSuiteResult {
  id: string
  configHash: string
  runTs: number
  runBy: string
  totalScenarios: number
  passedScenarios: number
  failedScenarios: number
  allPassed: boolean
  runs: ScenarioRun[]
}

const base = '/project-scenarios'

export const projectScenariosApi = {
  list: async (): Promise<ScenarioView[]> => (await http.get<ScenarioView[]>(base)).data,

  get: async (id: number): Promise<ScenarioView> => (await http.get<ScenarioView>(`${base}/${id}`)).data,

  create: async (input: ScenarioRequest): Promise<ScenarioView> =>
    (await http.post<ScenarioView>(base, input)).data,

  update: async (id: number, input: ScenarioRequest): Promise<ScenarioView> =>
    (await http.put<ScenarioView>(`${base}/${id}`, input)).data,

  remove: async (id: number): Promise<void> => {
    await http.delete(`${base}/${id}`)
  },

  run: async (id: number): Promise<ScenarioRun> =>
    (await http.post<ScenarioRun>(`${base}/${id}/run`, undefined, { timeout: 180000 })).data,

  runAll: async (): Promise<ScenarioSuiteResult> =>
    (await http.post<ScenarioSuiteResult>(`${base}/run`, undefined, { timeout: 300000 })).data,

  runs: async (limit = 30, scenarioId?: number): Promise<ScenarioRun[]> =>
    (await http.get<ScenarioRun[]>(`${base}/runs`, { params: { limit, scenarioId } })).data
}
