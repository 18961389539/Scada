import { http, readPage } from './http'

export interface RecipeParameter { key: string; name: string; tagId: number; unit: string | null; min: number | null; max: number | null; defaultValue: number | null; stagingTagId?: number | null }
export interface RecipeTemplate { id: number; name: string; areaId: number; unitId?: number | null; stagingApplyTagId?: number | null; staging?: boolean; description: string | null; dualApproval: boolean; revision: number; updatedTs: number; updatedBy: string | null; parameters: RecipeParameter[] }
export interface RecipeValue { key: string; value: number }
export interface Recipe { id: number; templateId: number; templateName: string; areaId: number; name: string; description: string | null; version: number; publishedVersion: number | null; versionStatus: string | null; hasDraft: boolean; stagingApplyTagId?: number | null; parameters: RecipeParameter[]; updatedTs: number; updatedBy: string | null; values: RecipeValue[]; note: string | null; source: string | null }
export interface RecipeVersion { version: number; note: string | null; source: string; status: string; stagingApplyTagId?: number | null; parameters: RecipeParameter[]; publishedTs: number | null; publishedBy: string | null; retiredTs: number | null; retiredBy: string | null; createdTs: number; createdBy: string; values: RecipeValue[]; batchCount: number }
export interface RecipeParamResult {
  key: string; name: string; tagId: number; target: number; before: number | null; readBack: number | null; status: string; message: string | null; checkedTs: number | null
  tolerance?: number | null; commandId?: string | null; confirmedBy?: string | null; approvedBy?: string | null; stagingTagId?: number | null
  latestReadBack?: number | null; latestCheckedTs?: number | null; latestCheckedBy?: string | null; latestMatches?: boolean | null
}
export interface RecipeParameterGroups { succeeded: RecipeParamResult[]; staged: RecipeParamResult[]; unknown: RecipeParamResult[]; failed: RecipeParamResult[]; notExecuted: RecipeParamResult[] }
export interface RecipeStagingResult { applyTagId: number; commandId: string | null; readBack: number | null; status: string | null; message: string | null }
export interface RecipeDownloadVerification { id: number; ts: number; userName: string; result: string; note: string | null }
export interface RecipeDownload {
  id: number; recipeId: number; recipeName: string; version: number; templateId: number; areaId: number; status: string; statusLabel: string; requestedBy: string; approvedBy: string | null
  approvalId: string | null; createdTs: number; startedTs: number | null; endedTs: number | null; written: number; message: string | null; results: RecipeParamResult[]
  doneCount: number; unknownCount: number; failedCount: number; skippedCount: number; needsFieldCheck: boolean
  stagedCount?: number; effective?: boolean; effectiveTs?: number | null; groups?: RecipeParameterGroups; staging?: RecipeStagingResult | null
  needsVerification?: boolean; verifyResolvedTs?: number | null
  verifiedBy: string | null; verifiedTs: number | null; verifyResult: string; verifyNote: string | null
  verifications?: RecipeDownloadVerification[]
}
export interface RecipeCheckRefusal { code: string; message: string }
export interface RecipeLastDownload { id: number; version: number; ts: number }
export interface RecipeParamCheck { key: string; name: string; tagId: number; tagName: string; unit: string | null; target: number; current: number | null; currentTolerance: number; checkedTs: number; refusals: string[]; refusalItems: RecipeCheckRefusal[]; lastValue: number | null; dualApproval: boolean }
export interface RecipeCheck { recipeId: number; version: number; dualApproval: boolean; ok: boolean; refusals: string[]; parameters: RecipeParamCheck[]; lastDownload: RecipeLastDownload | null; confirmationChallenge: string; confirmationExpiresTs: number; staging?: boolean; stagingApplyTagId?: number | null; stagingApplyTagName?: string | null; stagingApplyRefusals?: RecipeCheckRefusal[] }
export interface RecipeCompareRow {
  key: string; name: string; unit: string | null; tagId: number
  leftUnit: string | null; rightUnit: string | null; leftTagId: number | null; rightTagId: number | null
  left: number | null; right: number | null; different: boolean
}
export interface RecipeCompare { leftLabel: string; rightLabel: string; differences: number; rows: RecipeCompareRow[] }

export const recipeApi = {
  templates: async () => (await http.get<RecipeTemplate[]>('/recipes/templates')).data,
  saveTemplate: async (t: Omit<RecipeTemplate, 'id' | 'updatedTs' | 'updatedBy'> & { id?: number }) =>
    (t.id ? await http.put<RecipeTemplate>(`/recipes/templates/${t.id}`, t) : await http.post<RecipeTemplate>('/recipes/templates', t)).data,
  removeTemplate: async (id: number) => http.delete(`/recipes/templates/${id}`),
  list: async (templateId?: number) => (await http.get<Recipe[]>('/recipes', { params: { templateId } })).data,
  save: async (r: { id?: number; templateId: number; name: string; description: string | null; values: RecipeValue[]; note: string | null; version: number }) =>
    (r.id ? await http.put<{ recipe: Recipe; warnings: string[] }>(`/recipes/${r.id}`, r) : await http.post<{ recipe: Recipe; warnings: string[] }>('/recipes', r)).data,
  remove: async (id: number) => http.delete(`/recipes/${id}`),
  versions: async (id: number) => (await http.get<RecipeVersion[]>(`/recipes/${id}/versions`)).data,
  publish: async (id: number, version: number) => (await http.post<Recipe>(`/recipes/${id}/versions/${version}/publish`, {})).data,
  retire: async (id: number) => (await http.post<Recipe>(`/recipes/${id}/retire`, {})).data,
  restore: async (id: number, version: number) => (await http.post<Recipe>(`/recipes/${id}/versions/${version}/restore`, {})).data,
  compare: async (left: number, leftVersion: number | null, right: string, rightVersion: number | null) =>
    (await http.get<RecipeCompare>('/recipes/compare', { params: { left, leftVersion: leftVersion ?? undefined, right, rightVersion: rightVersion ?? undefined } })).data,
  upload: async (templateId: number, recipeId: number | null, name: string | null, note: string | null, confirmSimulated = false) =>
    (await http.post<{ recipe: Recipe; warnings: string[] }>('/recipes/upload', { templateId, recipeId, name, note, confirmSimulated })).data,
  check: async (id: number, version: number) => (await http.post<RecipeCheck>(`/recipes/${id}/check`, { version })).data,
  download: async (id: number, version: number, challenge: string) => {
    if (!challenge) throw new Error('recipe confirmation challenge is required')
    return (await http.post<RecipeDownload>(`/recipes/${id}/download`, { version, confirmed: true, challenge })).data
  },
  downloads: async (recipeId?: number, before?: number, attentionOnly?: boolean) =>
    readPage(await http.get<RecipeDownload[]>('/recipes/downloads', { params: { recipeId, before, attentionOnly } })),
  downloadStatus: async (id: number) => (await http.get<RecipeDownload>(`/recipes/downloads/${id}`)).data,
  verify: async (id: number, result: 1 | 2 | 3 | 4, note: string | null) =>
    (await http.post<RecipeDownload>(`/recipes/downloads/${id}/verify`, { result, note })).data,
  recheck: async (id: number) => (await http.post<RecipeDownload>(`/recipes/downloads/${id}/recheck`, {})).data,
  abort: async (id: number) => http.post(`/recipes/downloads/${id}/abort`)
}
