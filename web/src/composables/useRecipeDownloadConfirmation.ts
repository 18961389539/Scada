import { computed, ref } from 'vue'
import { recipeApi, type Recipe, type RecipeCheck, type RecipeDownload } from '../api/recipes'
import { formatRecipeNumber } from '../utils/recipeFormat'
import { tr } from '../i18n'

export interface RecipeCheckDifference {
  key: string
  name: string
  field: 'tag' | 'target' | 'current' | 'refusals' | 'missing'
  message: string
}

function fmt(value: number | null): string {
  return value == null ? '--' : formatRecipeNumber(value)
}

function sameNumber(left: number | null, right: number | null, tolerance: number): boolean {
  if (left == null || right == null) return left === right
  return Math.abs(left - right) <= Math.max(tolerance, 1e-9 * Math.max(Math.abs(left), Math.abs(right)))
}

export function diffRecipeChecks(before: RecipeCheck | null, after: RecipeCheck): RecipeCheckDifference[] {
  if (!before || before.recipeId !== after.recipeId || before.version !== after.version) return []
  const previous = new Map(before.parameters.map(parameter => [parameter.key, parameter]))
  const differences: RecipeCheckDifference[] = []
  for (const row of after.parameters) {
    const old = previous.get(row.key)
    if (!old) {
      differences.push({ key: row.key, name: row.name, field: 'missing', message: tr('recipeConfirmation.parameterChanged', [row.name]) })
      continue
    }
    if (old.tagId !== row.tagId || old.tagName !== row.tagName)
      differences.push({ key: row.key, name: row.name, field: 'tag', message: tr('recipeConfirmation.tagChanged', [row.name]) })
    if (Math.abs(old.target - row.target) > 1e-9)
      differences.push({ key: row.key, name: row.name, field: 'target', message: tr('recipeConfirmation.targetChanged', [row.name]) })
    if (!sameNumber(old.current, row.current, row.currentTolerance ?? 0))
      differences.push({ key: row.key, name: row.name, field: 'current', message: tr('recipeConfirmation.currentChanged', [row.name, fmt(old.current), fmt(row.current)]) })
    if (old.refusals.join('；') !== row.refusals.join('；'))
      differences.push({ key: row.key, name: row.name, field: 'refusals', message: tr('recipeConfirmation.refusalsChanged', [row.name]) })
  }
  for (const old of before.parameters) {
    if (!after.parameters.some(parameter => parameter.key === old.key))
      differences.push({ key: old.key, name: old.name, field: 'missing', message: tr('recipeConfirmation.parameterMissing', [old.name]) })
  }
  return differences
}

export function useRecipeDownloadConfirmation() {
  const check = ref<RecipeCheck | null>(null)
  const checking = ref(false)
  const submitting = ref(false)
  const differences = ref<RecipeCheckDifference[]>([])
  const needsReconfirm = ref(false)
  const message = ref('')
  let seq = 0
  let target: { id: number; version: number } | null = null
  const canConfirm = computed(() => !!check.value?.ok && !check.value.refusals.length && !checking.value && !submitting.value
    && !!target && check.value.recipeId === target.id && check.value.version === target.version)

  async function begin(recipe: Recipe, version = recipe.publishedVersion ?? recipe.version): Promise<RecipeCheck | null> {
    const token = ++seq
    target = { id: recipe.id, version }
    checking.value = true
    check.value = null
    differences.value = []
    needsReconfirm.value = false
    message.value = ''
    try {
      const result = await recipeApi.check(recipe.id, version)
      if (token !== seq) return null
      check.value = result
      return result
    } catch (error) {
      if (token !== seq) return null
      throw error
    } finally {
      if (token === seq) checking.value = false
    }
  }

  async function confirm(): Promise<RecipeDownload | null> {
    const baseline = check.value
    const current = target
    if (!baseline || !current || submitting.value || !canConfirm.value) return null
    const token = seq
    submitting.value = true
    differences.value = []
    needsReconfirm.value = false
    message.value = ''
    try {
      const fresh = await recipeApi.check(current.id, current.version)
      if (token !== seq) return null
      check.value = fresh
      if (!fresh.ok || !fresh.confirmationChallenge) {
        message.value = fresh.refusals.join('；')
        return null
      }
      const changed = diffRecipeChecks(baseline, fresh)
      if (changed.length) {
        differences.value = changed
        needsReconfirm.value = true
        message.value = tr('recipeConfirmation.changed')
        return null
      }
      return await recipeApi.download(current.id, current.version, fresh.confirmationChallenge)
    } finally {
      if (token === seq) submitting.value = false
    }
  }

  function invalidate(): void {
    seq++
    check.value = null
    checking.value = false
    submitting.value = false
    differences.value = []
    needsReconfirm.value = false
    message.value = ''
  }

  return { check, checking, submitting, differences, needsReconfirm, message, canConfirm, begin, confirm, invalidate }
}