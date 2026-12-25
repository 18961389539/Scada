import type { CommandSubmissionResult, CommandTrackingStatus, GatewayCommandStatus } from '../api/commandTypes'
import { isBusinessRejection, isDeviceTimeoutCode, parseApiError, requiresReconciliation } from '../api/apiError'

export type CommandFeedbackState = 'rejected' | 'not-sent' | 'accepted' | 'confirmed' | 'unknown'
export type WriteFeedbackState = 'not-sent' | 'pending-review' | 'readback-confirmed' | 'unknown'

export interface CommandSubmissionLike extends CommandSubmissionResult {
  pending?: boolean
  refusals?: string[] | null
}

export function classifyCommandResult(result: CommandSubmissionLike): CommandFeedbackState {
  if (result.pending) return 'accepted'
  const api = result.error ?? parseApiError(result)
  if (requiresReconciliation(api) || isDeviceTimeoutCode(result.errorCode)) return 'unknown'
  if (result.outcome === 'Unknown') return 'unknown'
  if (result.outcome === 'Failed') return 'rejected'
  if (result.outcome === 'NotSent') return result.refusals?.length || isBusinessRejection(api) ? 'rejected' : 'not-sent'
  if (result.outcome === 'Confirmed' || result.success) return 'confirmed'
  return 'rejected'
}

export function classifyCommandError(error: unknown): CommandFeedbackState {
  if (!(error as { response?: unknown })?.response) return 'unknown'
  const api = parseApiError(error)
  return requiresReconciliation(api) || isDeviceTimeoutCode(api?.code) ? 'unknown' : 'rejected'
}

export function feedbackForCommandResult(result: CommandSubmissionLike, mode: 'write' | 'momentary' = 'write'): CommandFeedbackState | 'pending' | 'ok' {
  if (mode === 'momentary') {
    if (result.pending) return 'pending'
    return result.success ? 'ok' : 'rejected'
  }
  return classifyCommandResult(result)
}

export function feedbackForCommandError(error: unknown, mode: 'write' | 'momentary' = 'write'): CommandFeedbackState | 'pending' | 'ok' {
  return mode === 'momentary' ? 'rejected' : classifyCommandError(error)
}

export function classifyCommandStatus(status: CommandTrackingStatus | GatewayCommandStatus | null): CommandFeedbackState | null {
  if (!status) return null
  const raw = status.result?.outcome ?? status.state
  if (raw === 'Confirmed' || raw === 'Executed') return 'confirmed'
  if (raw === 'Unknown') return 'unknown'
  if (raw === 'NotSent' || raw === 'Expired' || raw === 'Cancelled') return 'not-sent'
  if (raw === 'Failed' || raw === 'Rejected') return 'rejected'
  if (raw === 'Queued' || raw === 'Reserved' || raw === 'Authorized' || raw === 'Running' || raw === 'Pending' || raw === 'Executing') return 'accepted'
  return 'unknown'
}

const keys: Record<CommandFeedbackState, string> = {
  rejected: 'commandUx.stateRejected',
  'not-sent': 'commandUx.stateNotSent',
  accepted: 'commandUx.stateAccepted',
  confirmed: 'commandUx.stateConfirmed',
  unknown: 'commandUx.stateUnknown'
}

export function commandFeedbackKey(state: CommandFeedbackState): string {
  return keys[state]
}
export function writeFeedbackForResult(result: CommandSubmissionLike): WriteFeedbackState {
  if (result.pending) return 'pending-review'
  const api = result.error ?? parseApiError(result)
  if (requiresReconciliation(api) || isDeviceTimeoutCode(result.errorCode)) return 'unknown'
  if (result.outcome === 'Confirmed' || result.success) return 'readback-confirmed'
  if (result.outcome === 'Unknown') return 'unknown'
  return 'not-sent'
}

export function writeFeedbackForError(error: unknown): WriteFeedbackState {
  if (!(error as { response?: unknown })?.response) return 'unknown'
  const api = parseApiError(error)
  return requiresReconciliation(api) || isDeviceTimeoutCode(api?.code) ? 'unknown' : 'not-sent'
}
