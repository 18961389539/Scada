<template>
  <div class="page page--fill" v-loading="loading">
    <div class="panel scenario-panel">
      <div class="toolbar">
        <div class="toolbar-copy">
          <h3>{{ $t('projectScenarios.title') }}</h3>
          <p class="page-desc">{{ $t('projectScenarios.subtitle') }}</p>
        </div>
        <div class="toolbar-actions">
          <router-link to="/acceptance">
            <el-button :icon="ArrowLeft">{{ $t('projectScenarios.toAcceptance') }}</el-button>
          </router-link>
          <el-button :icon="Refresh" :disabled="loading || busy" @click="load">{{ $t('projectScenarios.refresh') }}</el-button>
          <el-button type="primary" :icon="VideoPlay" :loading="runningAll" :disabled="!hasEnabled || busy" @click="runAll">
            {{ $t('projectScenarios.runAll') }}
          </el-button>
          <el-button v-if="canConfigure" type="primary" :icon="Plus" :disabled="busy" @click="openCreate">
            {{ $t('projectScenarios.create') }}
          </el-button>
        </div>
      </div>

      <el-alert v-if="error" :title="error" type="error" show-icon :closable="false" class="block-gap" />
      <el-alert :title="$t('projectScenarios.simulationHint')" type="info" show-icon :closable="false" class="block-gap" />

      <el-card v-if="suite" shadow="never" class="suite-card">
        <div class="suite-head">
          <strong>{{ $t('projectScenarios.suiteResult') }}</strong>
          <el-tag :type="suite.allPassed ? 'success' : 'danger'" effect="light">{{ suiteSummary }}</el-tag>
          <span class="muted">{{ formatTime(suite.runTs) }} · {{ suite.runBy }} · {{ suite.id }}</span>
        </div>
        <el-table :data="suite.runs" size="small" data-test="scenario-suite-runs">
          <el-table-column prop="scenarioName" :label="$t('projectScenarios.name')" min-width="180" show-overflow-tooltip />
          <el-table-column :label="$t('projectScenarios.result')" width="100">
            <template #default="{ row }">
              <el-tag :type="row.passed ? 'success' : 'danger'" size="small" effect="light">
                {{ row.passed ? $t('projectScenarios.passed') : $t('projectScenarios.failed') }}
              </el-tag>
            </template>
          </el-table-column>
          <el-table-column :label="$t('projectScenarios.assertionSummary')" width="130">
            <template #default="{ row }">{{ row.passedAssertions }} / {{ row.totalAssertions }}</template>
          </el-table-column>
          <el-table-column prop="summary" :label="$t('projectScenarios.summary')" min-width="260" show-overflow-tooltip />
          <el-table-column width="90">
            <template #default="{ row }">
              <el-button link type="primary" size="small" @click="showRun(row)">
                {{ $t('projectScenarios.detail') }}
              </el-button>
            </template>
          </el-table-column>
        </el-table>
      </el-card>

      <div class="section-head">
        <strong>{{ $t('projectScenarios.scenariosSection') }}</strong>
        <span class="muted">{{ $t('projectScenarios.scenariosHint') }}</span>
      </div>
      <el-table :data="scenarios" size="small" :empty-text="$t('projectScenarios.empty')" data-test="scenario-table">
        <el-table-column :label="$t('projectScenarios.name')" min-width="220">
          <template #default="{ row }">
            <div class="scenario-name">{{ row.name }}</div>
            <div v-if="row.description" class="muted scenario-desc">{{ row.description }}</div>
          </template>
        </el-table-column>
        <el-table-column :label="$t('projectScenarios.enabled')" width="90">
          <template #default="{ row }">
            <el-tag :type="row.enabled ? 'success' : 'info'" size="small" effect="plain">
              {{ row.enabled ? $t('projectScenarios.on') : $t('projectScenarios.off') }}
            </el-tag>
          </template>
        </el-table-column>
        <el-table-column :label="$t('projectScenarios.blockPublish')" width="120">
          <template #default="{ row }">
            <el-tag :type="row.blockPublish ? 'warning' : 'info'" size="small" effect="plain">
              {{ row.blockPublish ? $t('projectScenarios.on') : $t('projectScenarios.off') }}
            </el-tag>
          </template>
        </el-table-column>
        <el-table-column :label="$t('projectScenarios.stepsCount')" width="90">
          <template #default="{ row }">{{ row.steps.length }}</template>
        </el-table-column>
        <el-table-column :label="$t('projectScenarios.assertionsCount')" width="90">
          <template #default="{ row }">{{ row.assertions.length }}</template>
        </el-table-column>
        <el-table-column :label="$t('projectScenarios.updatedAt')" min-width="190">
          <template #default="{ row }">
            <div>{{ formatTime(row.updatedTs) }}</div>
            <div class="muted">{{ row.updatedBy || '-' }}</div>
          </template>
        </el-table-column>
        <el-table-column :label="$t('projectScenarios.actions')" width="220" fixed="right">
          <template #default="{ row }">
            <el-button link type="primary" size="small" :loading="runningId === row.id" :disabled="busy" @click="runOne(row)">
              {{ $t('projectScenarios.run') }}
            </el-button>
            <el-button v-if="canConfigure" link type="primary" size="small" :disabled="busy" @click="openEdit(row)">
              {{ $t('projectScenarios.edit') }}
            </el-button>
            <el-button v-if="canConfigure" link type="danger" size="small" :disabled="busy" @click="removeScenario(row)">
              {{ $t('projectScenarios.delete') }}
            </el-button>
          </template>
        </el-table-column>
      </el-table>

      <div class="section-head">
        <strong>{{ $t('projectScenarios.runsSection') }}</strong>
        <span class="muted">{{ $t('projectScenarios.runsHint') }}</span>
      </div>
      <el-table :data="runs" size="small" :empty-text="$t('projectScenarios.noRuns')" data-test="scenario-runs">
        <el-table-column prop="scenarioName" :label="$t('projectScenarios.name')" min-width="180" show-overflow-tooltip />
        <el-table-column :label="$t('projectScenarios.result')" width="100">
          <template #default="{ row }">
            <el-tag :type="row.passed ? 'success' : 'danger'" size="small" effect="light">
              {{ row.passed ? $t('projectScenarios.passed') : $t('projectScenarios.failed') }}
            </el-tag>
          </template>
        </el-table-column>
        <el-table-column :label="$t('projectScenarios.assertionSummary')" width="130">
          <template #default="{ row }">{{ row.passedAssertions }} / {{ row.totalAssertions }}</template>
        </el-table-column>
        <el-table-column :label="$t('projectScenarios.duration')" width="100">
          <template #default="{ row }">{{ row.durationMs }} ms</template>
        </el-table-column>
        <el-table-column :label="$t('projectScenarios.startedAt')" min-width="180">
          <template #default="{ row }">
            <div>{{ formatTime(row.startedTs) }}</div>
            <div class="muted">{{ row.runBy || '-' }}</div>
          </template>
        </el-table-column>
        <el-table-column prop="summary" :label="$t('projectScenarios.summary')" min-width="260" show-overflow-tooltip />
        <el-table-column width="90">
          <template #default="{ row }">
            <el-button link type="primary" size="small" @click="showRun(row)">
              {{ $t('projectScenarios.detail') }}
            </el-button>
          </template>
        </el-table-column>
      </el-table>
    </div>

    <el-dialog
      v-model="dialogVisible"
      :title="editingId ? $t('projectScenarios.editTitle') : $t('projectScenarios.createTitle')"
      width="1060px"
      :close-on-click-modal="!saving"
      :close-on-press-escape="!saving"
      :show-close="!saving"
    >
      <el-alert v-if="formError" :title="formError" type="error" :closable="false" show-icon class="block-gap" />
      <el-form label-width="100px" class="scenario-form">
        <el-form-item :label="$t('projectScenarios.name')" required>
          <el-input v-model="form.name" maxlength="100" data-test="scenario-name" />
        </el-form-item>
        <el-form-item :label="$t('projectScenarios.description')">
          <el-input v-model="form.description" type="textarea" :rows="2" maxlength="500" data-test="scenario-description" />
        </el-form-item>
        <el-form-item :label="$t('projectScenarios.flags')">
          <el-checkbox v-model="form.enabled" data-test="scenario-enabled">{{ $t('projectScenarios.enabled') }}</el-checkbox>
          <el-checkbox v-model="form.blockPublish" data-test="scenario-block-publish">{{ $t('projectScenarios.blockPublish') }}</el-checkbox>
        </el-form-item>
      </el-form>

      <div class="section-head">
        <strong>{{ $t('projectScenarios.stepsSection') }}</strong>
        <span class="muted">{{ $t('projectScenarios.stepsHint') }}</span>
        <el-button size="small" :icon="Plus" data-test="scenario-add-step" @click="addStep">
          {{ $t('projectScenarios.addStep') }}
        </el-button>
      </div>
      <el-table :data="form.steps" size="small" border data-test="scenario-steps">
        <el-table-column type="index" :label="$t('projectScenarios.columnOrder')" width="56" />
        <el-table-column :label="$t('projectScenarios.columnAction')" width="170">
          <template #default="{ row }">
            <el-select v-model="row.action" size="small">
              <el-option value="set" :label="actionLabel('set')" />
              <el-option value="wait" :label="actionLabel('wait')" />
              <el-option value="device-offline" :label="actionLabel('device-offline')" />
              <el-option value="device-online" :label="actionLabel('device-online')" />
            </el-select>
          </template>
        </el-table-column>
        <el-table-column :label="$t('projectScenarios.columnParams')" min-width="520">
          <template #default="{ row }">
            <div class="param-row">
              <template v-if="row.action === 'set'">
                <span class="param-label">{{ $t('projectScenarios.tag') }}</span>
                <el-select v-model="row.tagId" size="small" filterable class="param-select">
                  <el-option v-for="tag in tagOptions" :key="tag.id" :value="tag.id" :label="tagOptionLabel(tag)" />
                </el-select>
                <span class="param-label">{{ $t('projectScenarios.value') }}</span>
                <el-input-number v-model="row.value" size="small" :controls="false" class="param-number" />
                <span class="param-label">{{ $t('projectScenarios.quality') }}</span>
                <el-select v-model="row.quality" size="small" class="param-quality">
                  <el-option v-for="quality in qualityOptions" :key="quality" :value="quality" :label="qualityLabel(quality)" />
                </el-select>
              </template>
              <template v-else-if="row.action === 'device-offline' || row.action === 'device-online'">
                <span class="param-label">{{ $t('projectScenarios.device') }}</span>
                <el-select v-model="row.deviceId" size="small" filterable class="param-select">
                  <el-option v-for="device in deviceOptions" :key="device.id" :value="device.id" :label="deviceOptionLabel(device)" />
                </el-select>
              </template>
              <span class="param-label">{{ $t('projectScenarios.waitMs') }}</span>
              <el-input-number v-model="row.waitMs" size="small" :min="0" :step="100" :controls="false" class="param-number" />
            </div>
          </template>
        </el-table-column>
        <el-table-column width="70">
          <template #default="{ $index }">
            <el-button link type="danger" size="small" @click="removeStep($index)">
              {{ $t('projectScenarios.remove') }}
            </el-button>
          </template>
        </el-table-column>
      </el-table>

      <div class="section-head">
        <strong>{{ $t('projectScenarios.assertionsSection') }}</strong>
        <span class="muted">{{ $t('projectScenarios.assertionsHint') }}</span>
        <el-button size="small" :icon="Plus" data-test="scenario-add-assertion" @click="addAssertion">
          {{ $t('projectScenarios.addAssertion') }}
        </el-button>
      </div>
      <el-table :data="form.assertions" size="small" border data-test="scenario-assertions">
        <el-table-column type="index" :label="$t('projectScenarios.columnOrder')" width="56" />
        <el-table-column :label="$t('projectScenarios.columnKind')" width="180">
          <template #default="{ row }">
            <el-select v-model="row.kind" size="small">
              <el-option value="alarm-raised" :label="assertionLabel('alarm-raised')" />
              <el-option value="alarm-not-raised" :label="assertionLabel('alarm-not-raised')" />
              <el-option value="downtime-open" :label="assertionLabel('downtime-open')" />
              <el-option value="counter-delta" :label="assertionLabel('counter-delta')" />
              <el-option value="tag-quality" :label="assertionLabel('tag-quality')" />
              <el-option value="tag-value" :label="assertionLabel('tag-value')" />
            </el-select>
          </template>
        </el-table-column>
        <el-table-column :label="$t('projectScenarios.columnParams')" min-width="520">
          <template #default="{ row }">
            <div class="param-row">
              <template v-if="row.kind === 'alarm-raised' || row.kind === 'alarm-not-raised'">
                <span class="param-label">{{ $t('projectScenarios.rule') }}</span>
                <el-select v-model="row.ruleId" size="small" filterable class="param-select">
                  <el-option v-for="rule in ruleOptions" :key="rule.id" :value="rule.id" :label="ruleOptionLabel(rule)" />
                </el-select>
              </template>
              <template v-else-if="row.kind === 'downtime-open'">
                <span class="param-label">{{ $t('projectScenarios.line') }}</span>
                <el-select v-model="row.lineId" size="small" filterable class="param-select">
                  <el-option v-for="line in lineOptions" :key="line.id" :value="line.id" :label="lineOptionLabel(line)" />
                </el-select>
                <span class="param-label">{{ $t('projectScenarios.state') }}</span>
                <el-input v-model="row.state" size="small" class="param-text" :placeholder="$t('projectScenarios.statePlaceholder')" />
              </template>
              <template v-else-if="row.kind === 'counter-delta'">
                <span class="param-label">{{ $t('projectScenarios.line') }}</span>
                <el-select v-model="row.lineId" size="small" filterable class="param-select">
                  <el-option v-for="line in lineOptions" :key="line.id" :value="line.id" :label="lineOptionLabel(line)" />
                </el-select>
                <span class="param-label">{{ $t('projectScenarios.counter') }}</span>
                <el-select v-model="row.counter" size="small" class="param-quality">
                  <el-option v-for="counter in counterOptions" :key="counter" :value="counter" :label="counterLabel(counter)" />
                </el-select>
                <span class="param-label">{{ $t('projectScenarios.expected') }}</span>
                <el-input-number v-model="row.expected" size="small" :controls="false" class="param-number" />
              </template>
              <template v-else-if="row.kind === 'tag-quality'">
                <span class="param-label">{{ $t('projectScenarios.tag') }}</span>
                <el-select v-model="row.tagId" size="small" filterable class="param-select">
                  <el-option v-for="tag in tagOptions" :key="tag.id" :value="tag.id" :label="tagOptionLabel(tag)" />
                </el-select>
                <span class="param-label">{{ $t('projectScenarios.quality') }}</span>
                <el-select v-model="row.quality" size="small" class="param-quality">
                  <el-option v-for="quality in qualityOptions" :key="quality" :value="quality" :label="qualityLabel(quality)" />
                </el-select>
              </template>
              <template v-else-if="row.kind === 'tag-value'">
                <span class="param-label">{{ $t('projectScenarios.tag') }}</span>
                <el-select v-model="row.tagId" size="small" filterable class="param-select">
                  <el-option v-for="tag in tagOptions" :key="tag.id" :value="tag.id" :label="tagOptionLabel(tag)" />
                </el-select>
                <span class="param-label">{{ $t('projectScenarios.expected') }}</span>
                <el-input-number v-model="row.expected" size="small" :controls="false" class="param-number" />
              </template>
            </div>
          </template>
        </el-table-column>
        <el-table-column width="70">
          <template #default="{ $index }">
            <el-button link type="danger" size="small" @click="removeAssertion($index)">
              {{ $t('projectScenarios.remove') }}
            </el-button>
          </template>
        </el-table-column>
      </el-table>

      <template #footer>
        <el-button :disabled="saving" @click="dialogVisible = false">{{ $t('projectScenarios.cancel') }}</el-button>
        <el-button type="primary" :loading="saving" data-test="scenario-save" @click="saveScenario">
          {{ $t('projectScenarios.save') }}
        </el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="runDialogVisible" :title="$t('projectScenarios.runDetailTitle')" width="900px">
      <template v-if="activeRun">
        <div class="run-head">
          <strong>{{ activeRun.scenarioName }}</strong>
          <el-tag :type="activeRun.passed ? 'success' : 'danger'" size="small" effect="light">
            {{ activeRun.passed ? $t('projectScenarios.passed') : $t('projectScenarios.failed') }}
          </el-tag>
          <span class="muted">{{ activeRun.id }} · {{ formatTime(activeRun.startedTs) }} · {{ activeRun.runBy }} · {{ activeRun.durationMs }} ms</span>
        </div>
        <el-alert
          :title="activeRun.summary"
          :type="activeRun.passed ? 'success' : 'error'"
          :closable="false"
          show-icon
          class="block-gap"
        />
        <h4>{{ $t('projectScenarios.stepsResult') }}</h4>
        <el-table :data="activeRun.steps" size="small" data-test="scenario-run-steps">
          <el-table-column prop="order" :label="$t('projectScenarios.columnOrder')" width="60" />
          <el-table-column :label="$t('projectScenarios.columnAction')" width="160">
            <template #default="{ row }">{{ actionLabel(row.action) }}</template>
          </el-table-column>
          <el-table-column prop="detail" :label="$t('projectScenarios.columnParams')" min-width="320" />
        </el-table>
        <h4>{{ $t('projectScenarios.assertionsResult') }}</h4>
        <el-table :data="activeRun.assertions" size="small" data-test="scenario-run-assertions">
          <el-table-column prop="order" :label="$t('projectScenarios.columnOrder')" width="60" />
          <el-table-column :label="$t('projectScenarios.result')" width="90">
            <template #default="{ row }">
              <el-tag :type="row.passed ? 'success' : 'danger'" size="small" effect="light">
                {{ row.passed ? $t('projectScenarios.passed') : $t('projectScenarios.failed') }}
              </el-tag>
            </template>
          </el-table-column>
          <el-table-column prop="target" :label="$t('projectScenarios.target')" min-width="180" show-overflow-tooltip />
          <el-table-column prop="expected" :label="$t('projectScenarios.expected')" min-width="130" show-overflow-tooltip />
          <el-table-column prop="actual" :label="$t('projectScenarios.actual')" min-width="130" show-overflow-tooltip />
        </el-table>
      </template>
    </el-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, reactive, ref } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import { ArrowLeft, Plus, Refresh, VideoPlay } from '@element-plus/icons-vue'
import { deviceApi, ruleApi, tagApi } from '../api'
import { oeeApi, type ProductionLine } from '../api/oee'
import { errorMessage } from '../api/http'
import {
  projectScenariosApi,
  type ScenarioAssertion,
  type ScenarioRequest,
  type ScenarioRun,
  type ScenarioStep,
  type ScenarioSuiteResult,
  type ScenarioView,
  type ScenarioAction,
  type ScenarioAssertionKind
} from '../api/projectScenarios'
import { can } from '../access/policies'
import { useAuthStore } from '../stores/auth'
import { formatTime } from '../utils'
import { tr } from '../i18n'
import type { AlarmRule, Device, Tag } from '../types'

interface StepDraft {
  action: ScenarioAction
  tagId?: number
  deviceId?: number
  value?: number
  waitMs: number
  quality: string
}

interface AssertionDraft {
  kind: ScenarioAssertionKind
  ruleId?: number
  tagId?: number
  lineId?: number
  counter: string
  expected?: number
  state: string
  quality: string
}

const auth = useAuthStore()
const canConfigure = computed(() => can(auth.user, 'Configure'))

const scenarios = ref<ScenarioView[]>([])
const runs = ref<ScenarioRun[]>([])
const suite = ref<ScenarioSuiteResult | null>(null)
const loading = ref(false)
const runningAll = ref(false)
const runningId = ref<number | null>(null)
const error = ref('')

const tags = ref<Tag[]>([])
const devices = ref<Device[]>([])
const rules = ref<AlarmRule[]>([])
const lines = ref<ProductionLine[]>([])

const dialogVisible = ref(false)
const editingId = ref<number | null>(null)
const saving = ref(false)
const formError = ref('')
const form = reactive<{
  name: string
  description: string
  enabled: boolean
  blockPublish: boolean
  steps: StepDraft[]
  assertions: AssertionDraft[]
}>({
  name: '',
  description: '',
  enabled: true,
  blockPublish: true,
  steps: [],
  assertions: []
})

const runDialogVisible = ref(false)
const activeRun = ref<ScenarioRun | null>(null)

const qualityOptions = ['Good', 'Bad', 'CommFailure', 'Uncertain']
const counterOptions = ['Good', 'Reject', 'Total']
const tagOptions = computed(() => tags.value)
const deviceOptions = computed(() => devices.value)
const ruleOptions = computed(() => rules.value)
const lineOptions = computed(() => lines.value)

const hasEnabled = computed(() => scenarios.value.some(item => item.enabled))
const busy = computed(() => runningAll.value || runningId.value !== null)
const suiteSummary = computed(() => {
  const current = suite.value
  if (!current) return ''
  return tr('projectScenarios.suiteSummary', [current.passedScenarios, current.totalScenarios])
})

function actionLabel(action: string): string {
  const map: Record<string, string> = {
    set: 'projectScenarios.actionSet',
    wait: 'projectScenarios.actionWait',
    'device-offline': 'projectScenarios.actionDeviceOffline',
    'device-online': 'projectScenarios.actionDeviceOnline'
  }
  return tr(map[action] ?? action)
}

function assertionLabel(kind: string): string {
  const map: Record<string, string> = {
    'alarm-raised': 'projectScenarios.assertionAlarmRaised',
    'alarm-not-raised': 'projectScenarios.assertionAlarmNotRaised',
    'downtime-open': 'projectScenarios.assertionDowntimeOpen',
    'counter-delta': 'projectScenarios.assertionCounterDelta',
    'tag-quality': 'projectScenarios.assertionTagQuality',
    'tag-value': 'projectScenarios.assertionTagValue'
  }
  return tr(map[kind] ?? kind)
}

function qualityLabel(quality: string): string {
  const map: Record<string, string> = {
    Good: 'projectScenarios.qualityGood',
    Bad: 'projectScenarios.qualityBad',
    CommFailure: 'projectScenarios.qualityCommFailure',
    Uncertain: 'projectScenarios.qualityUncertain'
  }
  return tr(map[quality] ?? quality)
}

function counterLabel(counter: string): string {
  const map: Record<string, string> = {
    Good: 'projectScenarios.counterGood',
    Reject: 'projectScenarios.counterReject',
    Total: 'projectScenarios.counterTotal'
  }
  return tr(map[counter] ?? counter)
}

function tagOptionLabel(tag: Tag): string {
  return `#${tag.id} ${tag.name}`
}

function deviceOptionLabel(device: Device): string {
  return `#${device.id} ${device.name}`
}

function ruleOptionLabel(rule: AlarmRule): string {
  return `#${rule.id} ${rule.message || rule.type}`
}

function lineOptionLabel(line: ProductionLine): string {
  return `#${line.id} ${line.name}`
}

async function load(): Promise<void> {
  loading.value = true
  error.value = ''
  try {
    const [list, recent] = await Promise.all([projectScenariosApi.list(), projectScenariosApi.runs(30)])
    scenarios.value = list
    runs.value = recent
  } catch (e) {
    error.value = errorMessage(e, tr('projectScenarios.loadFailed'))
  } finally {
    loading.value = false
  }
}

async function loadCatalogs(): Promise<void> {
  const [tagResult, deviceResult, ruleResult, lineResult] = await Promise.allSettled([
    tagApi.list(),
    deviceApi.list(),
    ruleApi.list(),
    oeeApi.lines()
  ])
  if (tagResult.status === 'fulfilled') tags.value = tagResult.value
  if (deviceResult.status === 'fulfilled') devices.value = deviceResult.value
  if (ruleResult.status === 'fulfilled') rules.value = ruleResult.value
  if (lineResult.status === 'fulfilled') lines.value = lineResult.value
}

async function refreshRuns(): Promise<void> {
  try {
    runs.value = await projectScenariosApi.runs(30)
  } catch (e) {
    error.value = errorMessage(e, tr('projectScenarios.loadFailed'))
  }
}

function emptyStep(): StepDraft {
  return { action: 'set', waitMs: 0, quality: 'Good' }
}

function emptyAssertion(): AssertionDraft {
  return { kind: 'alarm-raised', counter: 'Good', state: '', quality: 'Bad' }
}

function stepToDraft(step: ScenarioStep): StepDraft {
  return {
    action: (step.action as ScenarioAction) || 'set',
    tagId: step.tagId != null ? Number(step.tagId) : undefined,
    deviceId: step.deviceId != null ? Number(step.deviceId) : undefined,
    value: step.value != null ? Number(step.value) : undefined,
    waitMs: Number(step.waitMs ?? 0),
    quality: step.quality || 'Good'
  }
}

function assertionToDraft(assertion: ScenarioAssertion): AssertionDraft {
  return {
    kind: (assertion.kind as ScenarioAssertionKind) || 'alarm-raised',
    ruleId: assertion.ruleId != null ? Number(assertion.ruleId) : undefined,
    tagId: assertion.tagId != null ? Number(assertion.tagId) : undefined,
    lineId: assertion.lineId != null ? Number(assertion.lineId) : undefined,
    counter: assertion.counter || 'Good',
    expected: assertion.expected != null ? Number(assertion.expected) : undefined,
    state: assertion.state || '',
    quality: assertion.quality || 'Bad'
  }
}

function resetForm(): void {
  form.name = ''
  form.description = ''
  form.enabled = true
  form.blockPublish = true
  form.steps = [emptyStep()]
  form.assertions = [emptyAssertion()]
  formError.value = ''
}

function openCreate(): void {
  editingId.value = null
  resetForm()
  dialogVisible.value = true
}

function openEdit(row: ScenarioView): void {
  editingId.value = row.id
  form.name = row.name
  form.description = row.description || ''
  form.enabled = row.enabled
  form.blockPublish = row.blockPublish
  form.steps = row.steps.map(stepToDraft)
  form.assertions = row.assertions.map(assertionToDraft)
  formError.value = ''
  dialogVisible.value = true
}

function addStep(): void {
  form.steps.push(emptyStep())
}

function removeStep(index: number): void {
  form.steps.splice(index, 1)
}

function addAssertion(): void {
  form.assertions.push(emptyAssertion())
}

function removeAssertion(index: number): void {
  form.assertions.splice(index, 1)
}

function validateForm(): string {
  if (!form.name.trim()) return tr('projectScenarios.nameRequired')
  if (!form.steps.length) return tr('projectScenarios.stepsRequired')
  if (!form.assertions.length) return tr('projectScenarios.assertionsRequired')
  for (let i = 0; i < form.steps.length; i += 1) {
    const step = form.steps[i]
    const order = i + 1
    if (step.action === 'set' && !step.tagId) return tr('projectScenarios.stepTagRequired', [order])
    if ((step.action === 'device-offline' || step.action === 'device-online') && !step.deviceId) {
      return tr('projectScenarios.stepDeviceRequired', [order])
    }
    if (step.action === 'wait' && !(Number(step.waitMs) > 0)) return tr('projectScenarios.waitPositive', [order])
    if (step.action === 'set' && step.value == null) return tr('projectScenarios.valueRequired', [order])
  }
  for (let i = 0; i < form.assertions.length; i += 1) {
    const assertion = form.assertions[i]
    const order = i + 1
    if (assertion.kind === 'alarm-raised' || assertion.kind === 'alarm-not-raised') {
      if (!assertion.ruleId) return tr('projectScenarios.ruleRequired', [order])
    } else if (assertion.kind === 'downtime-open' || assertion.kind === 'counter-delta') {
      if (!assertion.lineId) return tr('projectScenarios.lineRequired', [order])
      if (assertion.kind === 'counter-delta' && assertion.expected == null) {
        return tr('projectScenarios.expectedRequired', [order])
      }
    } else if (assertion.kind === 'tag-quality') {
      if (!assertion.tagId) return tr('projectScenarios.assertionTagRequired', [order])
    } else if (assertion.kind === 'tag-value') {
      if (!assertion.tagId) return tr('projectScenarios.assertionTagRequired', [order])
      if (assertion.expected == null) return tr('projectScenarios.expectedRequired', [order])
    }
  }
  return ''
}

function buildRequest(): ScenarioRequest {
  return {
    name: form.name.trim(),
    description: form.description.trim(),
    enabled: form.enabled,
    blockPublish: form.blockPublish,
    steps: form.steps.map(step => ({
      action: step.action,
      tagId: step.action === 'set' ? step.tagId ?? null : null,
      deviceId: step.action === 'device-offline' || step.action === 'device-online' ? step.deviceId ?? null : null,
      value: step.action === 'set' ? step.value ?? 0 : null,
      waitMs: step.action === 'wait' ? Number(step.waitMs ?? 0) : Number(step.waitMs ?? 0),
      quality: step.action === 'set' ? step.quality || null : null
    })),
    assertions: form.assertions.map(assertion => ({
      kind: assertion.kind,
      ruleId: assertion.kind === 'alarm-raised' || assertion.kind === 'alarm-not-raised' ? assertion.ruleId ?? null : null,
      tagId: assertion.kind === 'tag-quality' || assertion.kind === 'tag-value' ? assertion.tagId ?? null : null,
      lineId: assertion.kind === 'downtime-open' || assertion.kind === 'counter-delta' ? assertion.lineId ?? null : null,
      counter: assertion.kind === 'counter-delta' ? assertion.counter : null,
      expected: assertion.kind === 'counter-delta' || assertion.kind === 'tag-value' ? assertion.expected ?? null : null,
      state: assertion.kind === 'downtime-open' ? assertion.state.trim() || null : null,
      quality: assertion.kind === 'tag-quality' ? assertion.quality || null : null
    }))
  }
}

async function saveScenario(): Promise<void> {
  const validation = validateForm()
  if (validation) {
    formError.value = validation
    return
  }
  saving.value = true
  formError.value = ''
  try {
    const body = buildRequest()
    if (editingId.value) await projectScenariosApi.update(editingId.value, body)
    else await projectScenariosApi.create(body)
    ElMessage.success(tr('projectScenarios.saveSuccess'))
    dialogVisible.value = false
    await load()
  } catch (e) {
    formError.value = errorMessage(e, tr('projectScenarios.saveFailed'))
  } finally {
    saving.value = false
  }
}

async function removeScenario(row: ScenarioView): Promise<void> {
  try {
    await ElMessageBox.confirm(
      tr('projectScenarios.confirmDelete', [row.name]),
      tr('projectScenarios.deleteTitle'),
      {
        type: 'warning',
        confirmButtonText: tr('projectScenarios.delete'),
        cancelButtonText: tr('projectScenarios.cancel')
      }
    )
  } catch {
    return
  }
  try {
    await projectScenariosApi.remove(row.id)
    ElMessage.success(tr('projectScenarios.deleteSuccess'))
    await load()
  } catch (e) {
    ElMessage.error(errorMessage(e, tr('projectScenarios.deleteFailed')))
  }
}

function showRun(run: ScenarioRun): void {
  activeRun.value = run
  runDialogVisible.value = true
}

async function runOne(row: ScenarioView): Promise<void> {
  runningId.value = row.id
  error.value = ''
  try {
    const result = await projectScenariosApi.run(row.id)
    showRun(result)
    if (result.passed) ElMessage.success(tr('projectScenarios.runSuccess', [row.name]))
    else ElMessage.warning(tr('projectScenarios.runFailed', [row.name]))
    await refreshRuns()
  } catch (e) {
    error.value = errorMessage(e, tr('projectScenarios.runFailed', [row.name]))
  } finally {
    runningId.value = null
  }
}

async function runAll(): Promise<void> {
  runningAll.value = true
  error.value = ''
  try {
    suite.value = await projectScenariosApi.runAll()
    if (suite.value.allPassed) ElMessage.success(tr('projectScenarios.runAllSuccess', [suite.value.passedScenarios]))
    else ElMessage.warning(tr('projectScenarios.runAllFailed', [suite.value.failedScenarios]))
    await refreshRuns()
  } catch (e) {
    error.value = errorMessage(e, tr('projectScenarios.runAllError'))
  } finally {
    runningAll.value = false
  }
}

onMounted(async () => {
  await Promise.all([load(), loadCatalogs()])
})
</script>

<style scoped>
.scenario-panel {
  display: flex;
  flex-direction: column;
}

.toolbar {
  align-items: flex-start;
}

.toolbar-copy h3 {
  margin: 0 0 var(--scada-space-1);
}

.toolbar-actions {
  display: flex;
  align-items: center;
  gap: var(--scada-space-2);
  flex-wrap: wrap;
}

.block-gap {
  margin-bottom: var(--scada-space-3);
}

.suite-card {
  margin-bottom: var(--scada-space-3);
}

.suite-head {
  display: flex;
  align-items: center;
  gap: var(--scada-space-2);
  flex-wrap: wrap;
  margin-bottom: var(--scada-space-2);
}

.section-head {
  display: flex;
  align-items: center;
  gap: var(--scada-space-2);
  flex-wrap: wrap;
  margin: var(--scada-space-4) 0 var(--scada-space-2);
}

.section-head .muted {
  flex: 1;
  min-width: 180px;
  font-size: 12px;
}

.scenario-name {
  font-weight: 600;
}

.scenario-desc {
  font-size: 12px;
  margin-top: 2px;
}

.scenario-form {
  margin-bottom: var(--scada-space-2);
}

.param-row {
  display: flex;
  align-items: center;
  gap: var(--scada-space-2);
  flex-wrap: wrap;
}

.param-label {
  color: var(--el-text-color-secondary);
  font-size: 12px;
  white-space: nowrap;
}

.param-select {
  width: 170px;
}

.param-number {
  width: 96px;
}

.param-quality {
  width: 116px;
}

.param-text {
  width: 120px;
}

.run-head {
  display: flex;
  align-items: center;
  gap: var(--scada-space-2);
  flex-wrap: wrap;
  margin-bottom: var(--scada-space-2);
}

.run-head .muted {
  font-size: 12px;
}

h4 {
  margin: var(--scada-space-3) 0 var(--scada-space-1);
  font-size: 13px;
}
</style>
