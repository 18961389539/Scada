import { http } from './http'
import type { components } from './generated/components'

export type SystemBuildInfo = components['schemas']['BuildInfo']

export const systemApi = {
  buildInfo: async (signal?: AbortSignal) =>
    (await http.get<SystemBuildInfo>('/system/build-info', { signal })).data
}
