<template>
  <div class="page loss-cost-page" v-loading="loading">
    <div class="panel">
      <div class="toolbar">
        <div class="toolbar-copy">
          <h3>{{ $t('oeeLossCost.title') }}</h3>
          <p class="page-desc">{{ $t('oeeLossCost.subtitle') }}</p>
        </div>
        <div class="toolbar-actions">
          <el-button :icon="Refresh" :disabled="loading" data-test="loss-cost-refresh" @click="loadAll">
            {{ $t('oeeLossCost.refresh') }}
          </el-button>
          <el-button :icon="Setting" :disabled="!canConfigure" data-test="loss-cost-config" @click="openConfig">
            {{ $t('oeeLossCost.openConfig') }}
          </el-button>
          <el-button type="primary" :icon="Plus" :disabled="!canConfigure" data-test="loss-cost-new-project" @click="openProject()">
            {{ $t('oeeLossCost.project.new') }}
          </el-button>
        </div>
      </div>

      <el-alert v-if="error" :title="error" type="error" show-icon :closable="false" class="block-gap" data-test="loss-cost-error" />

      <div class="toolbar wrap">
        <el-date-picker
          v-model="range"
          type="datetimerange"
          style="width: 340px"
          :aria-label="$t('oeeLossCost.filter.range')"
          :start-placeholder="$t('oeeLossCost.filter.range')"
          data-test="loss-cost-range"
        />
        <el-date-picker
          v-model="compareRange"
          type="datetimerange"
          clearable
          style="width: 340px"
          :aria-label="$t('oeeLossCost.filter.compare')"
          :placeholder="$t('oeeLossCost.filter.compare')"
          data-test="loss-cost-compare"
        />
        <el-select v-model="filters.lineId" clearable filterable :aria-label="$t('oeeLossCost.filter.line')" :placeholder="$t('oeeLossCost.filter.allLines')" style="width: 160px">
          <el-option v-for="l in lines" :key="l.id" :value="l.id" :label="l.name" />
        </el-select>
        <el-select v-model="filters.productId" clearable filterable :aria-label="$t('oeeLossCost.filter.product')" :placeholder="$t('oeeLossCost.filter.allProducts')" style="width: 150px">
          <el-option v-for="p in products" :key="p.id" :value="p.id" :label="p.name" />
        </el-select>
        <el-button type="primary" :loading="loading" data-test="loss-cost-query" @click="loadAll">{{ $t('oeeLossCost.filter.query') }}</el-button>
        <span class="muted tiny">{{ $t('oeeLossCost.filter.compareHint') }}</span>
      </div>

      <!-- 经营洞察 -->
      <div class="insight-grid">
        <article class="card insight-card" data-test="loss-cost-top-cause">
          <h4 class="label">{{ $t('oeeLossCost.kpi.todayTopCause') }}</h4>
          <template v-if="insights?.todayTopCause">
            <strong class="insight-main">{{ causeTitle(insights.todayTopCause) }}</strong>
            <span class="muted">
              {{ num(insights.todayTopCause.minutes) }} {{ $t('oeeLossCost.unit.minutes') }} ·
              {{ num(insights.todayTopCause.estimatedLostUnits) }} {{ $t('oeeLossCost.unit.units') }} ·
              {{ money(insights.todayTopCause.estimatedLossAmount, insights?.currency) }}
            </span>
          </template>
          <span v-else class="muted">{{ $t('oeeLossCost.kpi.none') }}</span>
          <span v-if="insights?.todaySummary" class="muted tiny">
            {{ $t('oeeLossCost.kpi.todayLoss') }}: {{ money(insights.todaySummary.estimatedLossAmount, insights.currency) }}
          </span>
        </article>

        <article class="card insight-card" data-test="loss-cost-month-loss">
          <h4 class="label">{{ $t('oeeLossCost.kpi.monthLoss') }}</h4>
          <strong class="insight-main">{{ money(insights?.monthSummary?.estimatedLossAmount, insights?.currency) }}</strong>
          <span class="muted">
            {{ num(insights?.monthSummary?.estimatedLostUnits) }} {{ $t('oeeLossCost.unit.units') }} ·
            {{ num(insights?.monthSummary?.minutes) }} {{ $t('oeeLossCost.unit.minutes') }}
          </span>
        </article>

        <article class="card insight-card" data-test="loss-cost-best-project">
          <h4 class="label">{{ $t('oeeLossCost.kpi.mostValuable') }}</h4>
          <template v-if="insights?.mostValuableProject">
            <strong class="insight-main">{{ insights.mostValuableProject.name }}</strong>
            <span class="muted">
              {{ $t('oeeLossCost.kpi.annualized') }}: {{ money(insights.mostValuableProject.annualizedSaving, insights.mostValuableProject.currency) }}
            </span>
            <span v-if="insights.mostValuableProject.paybackMonths != null" class="muted tiny">
              {{ $t('oeeLossCost.kpi.payback') }}: {{ num(insights.mostValuableProject.paybackMonths) }} {{ $t('oeeLossCost.kpi.months') }}
            </span>
          </template>
          <span v-else class="muted">{{ $t('oeeLossCost.kpi.noProject') }}</span>
        </article>

        <article class="card insight-card" data-test="loss-cost-top-devices">
          <h4 class="label">{{ $t('oeeLossCost.kpi.monthTopDevices') }}</h4>
          <ol v-if="insights?.monthTopDevices?.length" class="device-rank">
            <li v-for="d in insights.monthTopDevices" :key="`${d.deviceId ?? 'x'}-${d.deviceName}`">
              <span>{{ d.deviceName }}</span>
              <span class="muted">{{ num(d.minutes) }} {{ $t('oeeLossCost.unit.minutes') }} · {{ money(d.estimatedLossAmount, insights?.currency) }}</span>
            </li>
          </ol>
          <span v-else class="muted">{{ $t('oeeLossCost.kpi.none') }}</span>
        </article>
      </div>

      <!-- 损失原因 × 损失时间 × 损失产量 × 估算损失金额 -->
      <section class="loss-section" data-test="loss-cost-table">
        <div class="section-head">
          <strong>{{ $t('oeeLossCost.table.title') }}</strong>
          <span v-if="report" class="muted tiny">
            {{ formatTime(report.from) }} – {{ formatTime(report.to) }}
          </span>
        </div>
        <el-alert v-if="report?.gaps?.length" type="warning" :closable="false" show-icon class="block-gap" :title="$t('oeeLossCost.gaps.title')">
          <ul class="gap-list">
            <li v-for="(g, idx) in report.gaps" :key="idx">{{ gapLabel(g) }}</li>
          </ul>
        </el-alert>
        <el-table :data="report?.rows ?? []" size="small" border data-test="loss-cost-rows">
          <el-table-column type="index" width="52" />
          <el-table-column :label="$t('oeeLossCost.table.category')" min-width="140">
            <template #default="{ row }">
              <el-tag :type="catTag(row.category)" size="small" effect="light">{{ catLabel(row.category) }}</el-tag>
            </template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.table.duration')" width="110" align="right">
            <template #default="{ row }">{{ num(row.minutes) }} {{ $t('oeeLossCost.unit.minutes') }}</template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.table.lostUnits')" width="110" align="right">
            <template #default="{ row }">{{ num(row.estimatedLostUnits) }}</template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.table.amount')" min-width="150" align="right">
            <template #default="{ row }">
              <span v-if="row.estimatedLossAmount != null">{{ money(row.estimatedLossAmount, report?.currency) }}</span>
              <el-tag v-else type="info" size="small" effect="plain">{{ $t('oeeLossCost.table.missingAmount') }}</el-tag>
            </template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.table.percentAmount')" width="100" align="right">
            <template #default="{ row }">{{ pct(row.percentOfAmount) }}</template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.table.percentUnits')" width="100" align="right">
            <template #default="{ row }">{{ pct(row.percentOfUnits) }}</template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.table.count')" width="70" align="right" prop="count" />
          <el-table-column :label="$t('oeeLossCost.table.attribution')" width="110">
            <template #default="{ row }">{{ attrLabel(row.attribution) }}</template>
          </el-table-column>
        </el-table>
        <div v-if="report" class="total-bar" data-test="loss-cost-total">
          <strong>{{ $t('oeeLossCost.table.total') }}</strong>
          <span>{{ num(report.summary.minutes) }} {{ $t('oeeLossCost.unit.minutes') }}</span>
          <span>{{ num(report.summary.estimatedLostUnits) }} {{ $t('oeeLossCost.unit.units') }}</span>
          <strong>{{ money(report.summary.estimatedLossAmount, report.currency) }}</strong>
          <span v-if="report.summary.uncostedUnits > 0" class="muted">
            {{ $t('oeeLossCost.table.uncosted') }}: {{ num(report.summary.uncostedUnits) }} {{ $t('oeeLossCost.unit.units') }}
          </span>
          <span class="muted">{{ $t('oeeLossCost.table.oee') }}: {{ ratio(report.summary.oee) }}</span>
          <span class="muted">{{ $t('oeeLossCost.table.lossTimePercent') }}: {{ pct(report.summary.lossTimePercentOfPlanned) }}</span>
        </div>
      </section>

      <!-- 与基准期对比 -->
      <section v-if="report?.comparison" class="loss-section" data-test="loss-cost-comparison">
        <div class="section-head">
          <strong>{{ $t('oeeLossCost.comparison.title') }}</strong>
          <el-tag :type="report.comparison.improved ? 'success' : 'danger'" size="small" effect="light">
            {{ report.comparison.improved ? $t('oeeLossCost.comparison.improved') : $t('oeeLossCost.comparison.worsened') }}
          </el-tag>
          <span class="muted">
            {{ $t('oeeLossCost.comparison.baseline') }}: {{ money(report.comparison.baseline.estimatedLossAmount, report.currency) }} →
            {{ $t('oeeLossCost.comparison.current') }}: {{ money(report.comparison.current.estimatedLossAmount, report.currency) }}
            ({{ money(report.comparison.lossAmountDelta, report.currency) }}, {{ pct(report.comparison.lossAmountChangePercent) }})
          </span>
        </div>
        <el-table :data="report.comparison.rows" size="small" border>
          <el-table-column :label="$t('oeeLossCost.table.category')" min-width="130">
            <template #default="{ row }">{{ catLabel(row.category) }}</template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.comparison.baseline')" min-width="130" align="right">
            <template #default="{ row }">{{ money(row.baselineAmount, report.currency) }}</template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.comparison.current')" min-width="130" align="right">
            <template #default="{ row }">{{ money(row.currentAmount, report.currency) }}</template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.comparison.delta')" min-width="130" align="right">
            <template #default="{ row }">{{ money(row.amountDelta, report.currency) }}</template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.comparison.change')" width="100" align="right">
            <template #default="{ row }">{{ pct(row.amountChangePercent) }}</template>
          </el-table-column>
        </el-table>
      </section>

      <!-- 原因明细 / 设备 / 产线 -->
      <section class="loss-section">
        <div class="section-head"><strong>{{ $t('oeeLossCost.reasons.title') }}</strong></div>
        <el-table :data="report?.reasons ?? []" size="small" border max-height="360">
          <el-table-column type="index" width="52" />
          <el-table-column :label="$t('oeeLossCost.table.category')" width="120">
            <template #default="{ row }">{{ catLabel(row.category) }}</template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.reasons.reason')" min-width="170">
            <template #default="{ row }">{{ reasonLabel(row) }}</template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.table.duration')" width="100" align="right">
            <template #default="{ row }">{{ num(row.minutes) }} {{ $t('oeeLossCost.unit.minutes') }}</template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.table.lostUnits')" width="100" align="right">
            <template #default="{ row }">{{ num(row.estimatedLostUnits) }}</template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.table.amount')" min-width="130" align="right">
            <template #default="{ row }">{{ money(row.estimatedLossAmount, report?.currency) }}</template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.table.count')" width="70" align="right" prop="count" />
          <el-table-column :label="$t('oeeLossCost.table.attribution')" width="110">
            <template #default="{ row }">{{ attrLabel(row.attribution) }}</template>
          </el-table-column>
        </el-table>
      </section>

      <div class="split-grid">
        <section class="loss-section">
          <div class="section-head"><strong>{{ $t('oeeLossCost.devices.title') }}</strong></div>
          <el-table :data="report?.devices ?? []" size="small" border :empty-text="$t('oeeLossCost.kpi.none')">
            <el-table-column :label="$t('oeeLossCost.devices.device')" min-width="130" prop="deviceName" show-overflow-tooltip />
            <el-table-column :label="$t('oeeLossCost.devices.lines')" min-width="110">
              <template #default="{ row }">{{ (row.lineNames ?? []).join(', ') }}</template>
            </el-table-column>
            <el-table-column :label="$t('oeeLossCost.table.duration')" width="95" align="right">
              <template #default="{ row }">{{ num(row.minutes) }}</template>
            </el-table-column>
            <el-table-column :label="$t('oeeLossCost.table.amount')" min-width="120" align="right">
              <template #default="{ row }">{{ money(row.estimatedLossAmount, report?.currency) }}</template>
            </el-table-column>
            <el-table-column :label="$t('oeeLossCost.devices.topCategory')" width="100">
              <template #default="{ row }">{{ catLabel(row.topCategory) }}</template>
            </el-table-column>
          </el-table>
        </section>

        <section class="loss-section">
          <div class="section-head"><strong>{{ $t('oeeLossCost.lines.title') }}</strong></div>
          <el-table :data="report?.lines ?? []" size="small" border :empty-text="$t('oeeLossCost.kpi.none')">
            <el-table-column :label="$t('oeeLossCost.lines.line')" min-width="110" prop="lineName" show-overflow-tooltip />
            <el-table-column :label="$t('oeeLossCost.lines.margin')" width="90" align="right">
              <template #default="{ row }">{{ money(row.unitContributionMargin, report?.currency) }}</template>
            </el-table-column>
            <el-table-column :label="$t('oeeLossCost.lines.rateBasis')" width="110">
              <template #default="{ row }">{{ rateBasisLabel(row.rateBasis) }}</template>
            </el-table-column>
            <el-table-column :label="$t('oeeLossCost.table.duration')" width="95" align="right">
              <template #default="{ row }">{{ num(row.durationMs / 60000) }}</template>
            </el-table-column>
            <el-table-column :label="$t('oeeLossCost.table.lostUnits')" width="95" align="right">
              <template #default="{ row }">{{ num(row.estimatedLostUnits) }}</template>
            </el-table-column>
            <el-table-column :label="$t('oeeLossCost.table.amount')" min-width="120" align="right">
              <template #default="{ row }">{{ money(row.estimatedLossAmount, report?.currency) }}</template>
            </el-table-column>
            <el-table-column :label="$t('oeeLossCost.lines.uncosted')" width="95" align="right">
              <template #default="{ row }">{{ num(row.uncostedUnits) }}</template>
            </el-table-column>
          </el-table>
        </section>
      </div>

      <!-- 改善 / 改造项目收益对比 -->
      <section class="loss-section" data-test="loss-cost-projects">
        <div class="section-head">
          <strong>{{ $t('oeeLossCost.project.title') }}</strong>
          <span class="muted tiny">{{ $t('oeeLossCost.project.hint') }}</span>
        </div>
        <el-table :data="projects" size="small" border :empty-text="$t('oeeLossCost.project.empty')">
          <el-table-column type="expand">
            <template #default="{ row }">
              <div class="expand-body">
                <p>
                  {{ $t('oeeLossCost.project.baselineRange') }}: {{ formatTime(row.baselineFrom) }} – {{ formatTime(row.baselineTo) }} ·
                  {{ $t('oeeLossCost.project.baselineAmount') }}: {{ money(row.baseline.estimatedLossAmount, row.currency) }}
                </p>
                <p>
                  {{ $t('oeeLossCost.project.afterRange') }}: {{ formatTime(row.afterFrom) }} – {{ formatTime(row.afterTo) }} ·
                  {{ $t('oeeLossCost.project.afterAmount') }}: {{ money(row.after.estimatedLossAmount, row.currency) }}
                </p>
                <p>{{ $t('oeeLossCost.project.investment') }}: {{ money(row.investmentAmount, row.currency) }} · {{ $t('oeeLossCost.project.basis') }}: {{ $t('oeeLossCost.basis.actual') }}</p>
                <p v-if="row.deviceName">{{ $t('oeeLossCost.project.deviceName') }}: {{ row.deviceName }}</p>
                <p v-if="row.description">{{ row.description }}</p>
                <p v-if="row.dataGaps?.length" class="muted">{{ $t('oeeLossCost.project.gaps') }}: {{ row.dataGaps.map(gapText).join(', ') }}</p>
              </div>
            </template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.project.name')" min-width="150" prop="name" show-overflow-tooltip />
          <el-table-column :label="$t('oeeLossCost.project.line')" width="100" prop="lineName" show-overflow-tooltip />
          <el-table-column :label="$t('oeeLossCost.project.type')" width="95">
            <template #default="{ row }">{{ lookup(typeKey, row.type, 'oeeLossCost.projectType.other') }}</template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.project.status')" width="90">
            <template #default="{ row }">
              <el-tag :type="statusTag[row.status] ?? 'info'" size="small" effect="plain">{{ lookup(statusKey, row.status, 'oeeLossCost.projectStatus.planned') }}</el-tag>
            </template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.project.baselinePerDay')" min-width="120" align="right">
            <template #default="{ row }">{{ money(row.baselinePerDay, row.currency) }}</template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.project.afterPerDay')" min-width="120" align="right">
            <template #default="{ row }">{{ money(row.afterPerDay, row.currency) }}</template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.project.dailySaving')" min-width="110" align="right">
            <template #default="{ row }">{{ money(row.dailySaving, row.currency) }}</template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.project.annualizedSaving')" min-width="130" align="right">
            <template #default="{ row }"><strong>{{ money(row.annualizedSaving, row.currency) }}</strong></template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.project.payback')" width="100" align="right">
            <template #default="{ row }">{{ num(row.paybackMonths) }}</template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.project.roi')" width="90" align="right">
            <template #default="{ row }">{{ ratio(row.roi) }}</template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.project.oeeDelta')" width="100" align="right">
            <template #default="{ row }">{{ signedRatio(row.oeeDelta) }}</template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.project.verdict')" width="100">
            <template #default="{ row }">
              <el-tag :type="verdictTag[row.verdict] ?? 'info'" size="small" effect="light">{{ lookup(verdictKey, row.verdict, 'oeeLossCost.verdict.insufficientData') }}</el-tag>
            </template>
          </el-table-column>
          <el-table-column v-if="canConfigure" :label="$t('oeeLossCost.project.actions')" width="130" fixed="right">
            <template #default="{ row }">
              <el-button link type="primary" size="small" @click="openProject(row)">{{ $t('oeeLossCost.project.edit') }}</el-button>
              <el-button link type="danger" size="small" @click="removeProject(row)">{{ $t('oeeLossCost.project.delete') }}</el-button>
            </template>
          </el-table-column>
        </el-table>
      </section>

      <!-- 维修后产能恢复 -->
      <section class="loss-section" data-test="loss-cost-recovery">
        <div class="section-head">
          <strong>{{ $t('oeeLossCost.recovery.title') }}</strong>
          <span class="muted tiny">{{ $t('oeeLossCost.recovery.hint') }}</span>
          <el-select v-model="recoveryDays" size="small" style="width: 110px" :aria-label="$t('oeeLossCost.recovery.days')" @change="loadRecovery">
            <el-option :value="7" :label="`7 ${$t('oeeLossCost.unit.days')}`" />
            <el-option :value="30" :label="`30 ${$t('oeeLossCost.unit.days')}`" />
            <el-option :value="90" :label="`90 ${$t('oeeLossCost.unit.days')}`" />
          </el-select>
        </div>
        <el-table :data="recovery" size="small" border :empty-text="$t('oeeLossCost.recovery.empty')">
          <el-table-column :label="$t('oeeLossCost.recovery.device')" min-width="130">
            <template #default="{ row }">{{ row.deviceName || row.lineName }}</template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.recovery.reason')" min-width="110" prop="reasonName" show-overflow-tooltip />
          <el-table-column :label="$t('oeeLossCost.recovery.faultStart')" min-width="140">
            <template #default="{ row }">{{ formatTime(row.faultStartTs) }}</template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.recovery.repairEnd')" min-width="140">
            <template #default="{ row }">{{ formatTime(row.repairEndTs) }}</template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.recovery.repairMinutes')" width="95" align="right">
            <template #default="{ row }">{{ num(row.repairMinutes) }}</template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.recovery.baseline')" width="105" align="right">
            <template #default="{ row }">{{ num(row.baselineUnitsPerHour) }}</template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.recovery.firstHour')" width="105" align="right">
            <template #default="{ row }">{{ pct(row.firstHourRecoveryPercent) }}</template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.recovery.avg')" width="95" align="right">
            <template #default="{ row }">{{ pct(row.avgRecoveryPercent) }}</template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.recovery.timeToRecover')" width="110" align="right">
            <template #default="{ row }">{{ row.timeToRecoverMs != null ? `${num(row.timeToRecoverMs / 3600000)} h` : '—' }}</template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.recovery.statusLabel')" width="100">
            <template #default="{ row }">
              <el-tag :type="recoveryStatusTag[row.status] ?? 'info'" size="small" effect="light">{{ lookup(recoveryStatusKey, row.status, 'oeeLossCost.recovery.status.insufficientData') }}</el-tag>
            </template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.recovery.basisLabel')" width="110">
            <template #default="{ row }">{{ lookup(recoveryBasisKey, row.basis, 'oeeLossCost.recovery.basis.runHour') }}</template>
          </el-table-column>
        </el-table>
      </section>

      <!-- 月度设备改善报告 -->
      <section v-if="canConfigure" class="loss-section" data-test="loss-cost-reports">
        <div class="section-head">
          <strong>{{ $t('oeeLossCost.reports.title') }}</strong>
          <span class="muted tiny">{{ $t('oeeLossCost.reports.hint') }}</span>
          <el-date-picker v-model="reportMonth" type="month" value-format="YYYY-MM" style="width: 150px" :placeholder="$t('oeeLossCost.reports.generateHint')" :aria-label="$t('oeeLossCost.reports.month')" />
          <el-button type="primary" size="small" :loading="generating" data-test="loss-cost-generate-report" @click="generateReport">{{ $t('oeeLossCost.reports.generate') }}</el-button>
        </div>
        <el-table :data="reports" size="small" border :empty-text="$t('oeeLossCost.reports.empty')">
          <el-table-column :label="$t('oeeLossCost.reports.month')" width="100" prop="month" />
          <el-table-column :label="$t('oeeLossCost.reports.generatedTs')" min-width="150">
            <template #default="{ row }">{{ formatTime(row.generatedTs) }}</template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.reports.duration')" width="110" align="right">
            <template #default="{ row }">{{ num(row.durationMs / 60000) }} {{ $t('oeeLossCost.unit.minutes') }}</template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.reports.units')" width="100" align="right">
            <template #default="{ row }">{{ num(row.estimatedLostUnits) }}</template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.reports.amount')" min-width="130" align="right">
            <template #default="{ row }">{{ money(row.estimatedLossAmount, row.currency) }}</template>
          </el-table-column>
          <el-table-column :label="$t('oeeLossCost.reports.actions')" width="90">
            <template #default="{ row }">
              <el-button link type="primary" size="small" :loading="reportLoading" @click="openReport(row.month)">{{ $t('oeeLossCost.reports.view') }}</el-button>
            </template>
          </el-table-column>
        </el-table>
      </section>
    </div>

    <!-- 成本配置对话框 -->
    <el-dialog v-model="configVisible" :title="$t('oeeLossCost.config.title')" width="900px" destroy-on-close>
      <div class="config-head">
        <label>{{ $t('oeeLossCost.config.currency') }}</label>
        <el-input v-model="configForm.currency" style="width: 100px" maxlength="8" />
        <label>{{ $t('oeeLossCost.config.defaultMargin') }}</label>
        <el-input-number v-model="configForm.defaultUnitContributionMargin" :min="0" :precision="2" :controls="false" style="width: 130px" />
        <label>{{ $t('oeeLossCost.config.defaultScrap') }}</label>
        <el-input-number v-model="configForm.defaultUnitScrapCost" :min="0" :precision="2" :controls="false" style="width: 130px" />
        <label>{{ $t('oeeLossCost.config.defaultReject') }}</label>
        <el-input-number v-model="configForm.defaultUnitRejectCost" :min="0" :precision="2" :controls="false" style="width: 130px" />
        <span class="muted tiny">{{ $t('oeeLossCost.config.revision') }}: {{ configRevision }} · {{ configMeta }}</span>
      </div>

      <div class="section-head">
        <strong>{{ $t('oeeLossCost.config.rates') }}</strong>
        <span class="muted tiny">{{ $t('oeeLossCost.config.ratesHint') }}</span>
        <el-button size="small" :icon="Plus" @click="addRate">{{ $t('oeeLossCost.config.addRate') }}</el-button>
      </div>
      <el-table :data="configForm.rates" size="small" border :empty-text="$t('oeeLossCost.config.noRates')">
        <el-table-column :label="$t('oeeLossCost.filter.line')" min-width="140">
          <template #default="{ row }">
            <el-select v-model="row.lineId" clearable filterable :placeholder="$t('oeeLossCost.filter.allLines')">
              <el-option v-for="l in lines" :key="l.id" :value="l.id" :label="l.name" />
            </el-select>
          </template>
        </el-table-column>
        <el-table-column :label="$t('oeeLossCost.filter.product')" min-width="140">
          <template #default="{ row }">
            <el-select v-model="row.productId" clearable filterable :placeholder="$t('oeeLossCost.filter.allProducts')">
              <el-option v-for="p in products" :key="p.id" :value="p.id" :label="p.name" />
            </el-select>
          </template>
        </el-table-column>
        <el-table-column :label="$t('oeeLossCost.lines.margin')" width="120">
          <template #default="{ row }"><el-input-number v-model="row.unitContributionMargin" :min="0" :precision="2" :controls="false" style="width: 100%" /></template>
        </el-table-column>
        <el-table-column :label="$t('oeeLossCost.lines.scrap')" width="120">
          <template #default="{ row }"><el-input-number v-model="row.unitScrapCost" :min="0" :precision="2" :controls="false" style="width: 100%" /></template>
        </el-table-column>
        <el-table-column :label="$t('oeeLossCost.lines.reject')" width="120">
          <template #default="{ row }"><el-input-number v-model="row.unitRejectCost" :min="0" :precision="2" :controls="false" style="width: 100%" /></template>
        </el-table-column>
        <el-table-column :label="$t('oeeLossCost.config.note')" min-width="130">
          <template #default="{ row }"><el-input v-model="row.note" maxlength="100" /></template>
        </el-table-column>
        <el-table-column width="70">
          <template #default="{ $index }">
            <el-button link type="danger" size="small" @click="configForm.rates.splice($index, 1)">{{ $t('oeeLossCost.config.remove') }}</el-button>
          </template>
        </el-table-column>
      </el-table>

      <div class="section-head">
        <strong>{{ $t('oeeLossCost.config.rules') }}</strong>
        <span class="muted tiny">{{ $t('oeeLossCost.config.rulesHint') }}</span>
        <el-button size="small" :icon="Plus" @click="addRule">{{ $t('oeeLossCost.config.addRule') }}</el-button>
      </div>
      <el-table :data="configForm.attributionRules" size="small" border :empty-text="$t('oeeLossCost.config.noRules')">
        <el-table-column :label="$t('oeeLossCost.config.ruleCode')" min-width="130">
          <template #default="{ row }"><el-input v-model="row.reasonCode" maxlength="60" /></template>
        </el-table-column>
        <el-table-column :label="$t('oeeLossCost.config.ruleKeyword')" min-width="150">
          <template #default="{ row }"><el-input v-model="row.reasonKeyword" maxlength="100" /></template>
        </el-table-column>
        <el-table-column :label="$t('oeeLossCost.config.ruleCategory')" min-width="140">
          <template #default="{ row }">
            <el-select v-model="row.category">
              <el-option v-for="c in categories" :key="c" :value="c" :label="catLabel(c)" />
            </el-select>
          </template>
        </el-table-column>
        <el-table-column :label="$t('oeeLossCost.config.note')" min-width="150">
          <template #default="{ row }"><el-input v-model="row.note" maxlength="100" /></template>
        </el-table-column>
        <el-table-column width="70">
          <template #default="{ $index }">
            <el-button link type="danger" size="small" @click="configForm.attributionRules.splice($index, 1)">{{ $t('oeeLossCost.config.remove') }}</el-button>
          </template>
        </el-table-column>
      </el-table>

      <template #footer>
        <el-button @click="configVisible = false">{{ $t('oeeLossCost.config.cancel') }}</el-button>
        <el-button type="primary" :loading="configSaving" data-test="loss-cost-save-config" @click="saveConfig">{{ $t('oeeLossCost.config.save') }}</el-button>
      </template>
    </el-dialog>

    <!-- 改善项目对话框 -->
    <el-dialog v-model="projectVisible" :title="editingProjectId == null ? $t('oeeLossCost.project.new') : $t('oeeLossCost.project.edit')" width="640px" destroy-on-close>
      <el-form label-width="150px">
        <el-form-item :label="$t('oeeLossCost.project.form.name')" required>
          <el-input v-model="projectForm.name" maxlength="100" />
        </el-form-item>
        <el-form-item :label="$t('oeeLossCost.project.form.type')">
          <el-select v-model="projectForm.type" style="width: 100%">
            <el-option v-for="t in projectTypes" :key="t" :value="t" :label="lookup(typeKey, t, 'oeeLossCost.projectType.other')" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('oeeLossCost.project.form.status')">
          <el-select v-model="projectForm.status" style="width: 100%">
            <el-option v-for="s in projectStatuses" :key="s" :value="s" :label="lookup(statusKey, s, 'oeeLossCost.projectStatus.planned')" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('oeeLossCost.project.form.line')" required>
          <el-select v-model="projectForm.lineId" style="width: 100%">
            <el-option v-for="l in lines" :key="l.id" :value="l.id" :label="l.name" :disabled="!can(auth.user, 'Configure', l.areaId)" />
          </el-select>
        </el-form-item>
        <el-form-item :label="$t('oeeLossCost.project.form.deviceName')">
          <el-input v-model="projectForm.deviceName" maxlength="100" />
        </el-form-item>
        <el-form-item :label="$t('oeeLossCost.project.form.description')">
          <el-input v-model="projectForm.description" type="textarea" :rows="2" maxlength="500" />
        </el-form-item>
        <el-form-item :label="$t('oeeLossCost.project.form.baseline')" required>
          <el-date-picker v-model="projectForm.baselineRange" type="datetimerange" style="width: 100%" />
        </el-form-item>
        <el-form-item :label="$t('oeeLossCost.project.form.after')" required>
          <el-date-picker v-model="projectForm.afterRange" type="datetimerange" style="width: 100%" />
        </el-form-item>
        <el-form-item :label="$t('oeeLossCost.project.form.investment')">
          <el-input-number v-model="projectForm.investmentAmount" :min="0" :precision="2" :step="1000" style="width: 220px" />
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="projectVisible = false">{{ $t('oeeLossCost.config.cancel') }}</el-button>
        <el-button type="primary" :loading="projectSaving" data-test="loss-cost-save-project" @click="saveProject">{{ $t('oeeLossCost.config.save') }}</el-button>
      </template>
    </el-dialog>

    <!-- 月度设备改善报告对话框 -->
    <el-dialog v-model="reportVisible" :title="$t('oeeLossCost.reports.dialogTitle', [reportDetail?.month ?? ''])" width="900px" destroy-on-close>
      <div class="report-actions">
        <el-button size="small" @click="copyMarkdown">{{ $t('oeeLossCost.reports.copy') }}</el-button>
      </div>
      <pre class="report-markdown" data-test="loss-cost-report-markdown">{{ reportDetail?.markdown }}</pre>
    </el-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, reactive, ref } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import { Plus, Refresh, Setting } from '@element-plus/icons-vue'
import { oeeApi, type ProductionLine, type ProductionProduct } from '../api/oee'
import {
  oeeLossCostApi,
  type ImprovementEvaluation,
  type ImprovementProjectInput,
  type ImprovementProjectStatus,
  type ImprovementProjectType,
  type ImprovementReportInfo,
  type ImprovementReportRecord,
  type LossCostCategory,
  type LossCostConfig,
  type LossCostGap,
  type LossCostInsights,
  type LossCostReport,
  type LossCostTopCause,
  type RepairRecoveryRow
} from '../api/oeeLossCost'
import { errorMessage } from '../api/http'
import { can, canGlobal } from '../access/policies'
import { useAuthStore } from '../stores/auth'
import { formatTime } from '../utils'
import { tr } from '../i18n'

const auth = useAuthStore()
const canConfigure = computed(() => canGlobal(auth.user, 'Configure'))
const loading = ref(false)
const error = ref('')
const lines = ref<ProductionLine[]>([])
const products = ref<ProductionProduct[]>([])
const report = ref<LossCostReport | null>(null)
const insights = ref<LossCostInsights | null>(null)
const projects = ref<ImprovementEvaluation[]>([])
const recovery = ref<RepairRecoveryRow[]>([])
const reports = ref<ImprovementReportInfo[]>([])
const recoveryDays = ref(30)
const recoveryThreshold = 0.95

function startOfToday(): number {
  const d = new Date()
  d.setHours(0, 0, 0, 0)
  return d.getTime()
}
const range = ref<[Date, Date]>([new Date(startOfToday()), new Date()])
const compareRange = ref<[Date, Date] | null>(null)
const filters = reactive<{ lineId?: number; productId?: number }>({ lineId: undefined, productId: undefined })

const categories: LossCostCategory[] = ['Fault', 'Starved', 'Blocked', 'Changeover', 'Waiting', 'MicroStop', 'SpeedLoss', 'Quality', 'Other']
const catKey: Record<LossCostCategory, string> = {
  Fault: 'oeeLossCost.cat.fault',
  Starved: 'oeeLossCost.cat.starved',
  Blocked: 'oeeLossCost.cat.blocked',
  Changeover: 'oeeLossCost.cat.changeover',
  Waiting: 'oeeLossCost.cat.waiting',
  MicroStop: 'oeeLossCost.cat.microStop',
  SpeedLoss: 'oeeLossCost.cat.speedLoss',
  Quality: 'oeeLossCost.cat.quality',
  Other: 'oeeLossCost.cat.other'
}
type TagType = 'success' | 'warning' | 'info' | 'danger'
const catTagMap: Record<LossCostCategory, TagType> = {
  Fault: 'danger', Starved: 'warning', Blocked: 'warning', Changeover: 'info', Waiting: 'info',
  MicroStop: 'info', SpeedLoss: 'warning', Quality: 'danger', Other: 'info'
}
const attrKey: Record<string, string> = { auto: 'oeeLossCost.attr.auto', rule: 'oeeLossCost.attr.rule', mixed: 'oeeLossCost.attr.mixed' }
const gapKey: Record<string, string> = {
  missing_contribution_margin: 'oeeLossCost.gap.missing_contribution_margin',
  scrap_cost_fallback_to_margin: 'oeeLossCost.gap.scrap_cost_fallback_to_margin',
  reject_cost_fallback_to_margin: 'oeeLossCost.gap.reject_cost_fallback_to_margin',
  missing_ideal_cycle: 'oeeLossCost.gap.missing_ideal_cycle',
  unknown: 'oeeLossCost.gap.unknown'
}
const rateBasisKey: Record<string, string> = {
  default: 'oeeLossCost.rateBasis.default', line: 'oeeLossCost.rateBasis.line', product: 'oeeLossCost.rateBasis.product',
  'line-product': 'oeeLossCost.rateBasis.lineProduct', none: 'oeeLossCost.rateBasis.none'
}
const typeKey: Record<string, string> = {
  retrofit: 'oeeLossCost.projectType.retrofit', process: 'oeeLossCost.projectType.process',
  maintenance: 'oeeLossCost.projectType.maintenance', other: 'oeeLossCost.projectType.other'
}
const statusKey: Record<string, string> = {
  planned: 'oeeLossCost.projectStatus.planned', running: 'oeeLossCost.projectStatus.running',
  completed: 'oeeLossCost.projectStatus.completed', closed: 'oeeLossCost.projectStatus.closed'
}
const statusTag: Record<string, TagType> = { planned: 'info', running: 'warning', completed: 'success', closed: 'info' }
const verdictKey: Record<string, string> = {
  saving: 'oeeLossCost.verdict.saving', worse: 'oeeLossCost.verdict.worse',
  'no-change': 'oeeLossCost.verdict.noChange', 'insufficient-data': 'oeeLossCost.verdict.insufficientData'
}
const verdictTag: Record<string, TagType> = { saving: 'success', worse: 'danger', 'no-change': 'info', 'insufficient-data': 'warning' }
const recoveryStatusKey: Record<string, string> = {
  recovered: 'oeeLossCost.recovery.status.recovered', 'not-recovered': 'oeeLossCost.recovery.status.notRecovered',
  'insufficient-data': 'oeeLossCost.recovery.status.insufficientData'
}
const recoveryStatusTag: Record<string, TagType> = { recovered: 'success', 'not-recovered': 'danger', 'insufficient-data': 'info' }
const recoveryBasisKey: Record<string, string> = {
  'run-hour': 'oeeLossCost.recovery.basis.runHour', 'clock-hour': 'oeeLossCost.recovery.basis.clockHour'
}
const projectTypes: ImprovementProjectType[] = ['retrofit', 'process', 'maintenance', 'other']
const projectStatuses: ImprovementProjectStatus[] = ['planned', 'running', 'completed', 'closed']

const moneyFmt = new Intl.NumberFormat('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 })
const numFmt = new Intl.NumberFormat('en-US', { maximumFractionDigits: 2 })
const currencyCode = computed(() => report.value?.currency ?? insights.value?.currency ?? 'CNY')

function money(v?: number | null, currency?: string): string {
  if (v == null) return '—'
  const cur = currency ?? currencyCode.value
  return (cur === 'CNY' ? '¥' : `${cur} `) + moneyFmt.format(v)
}
function num(v?: number | null): string {
  return v == null ? '—' : numFmt.format(v)
}
function pct(v?: number | null): string {
  return v == null ? '—' : `${v.toFixed(1)}%`
}
function ratio(v?: number | null): string {
  return v == null ? '—' : `${(v * 100).toFixed(1)}%`
}
function signedRatio(v?: number | null): string {
  if (v == null) return '—'
  const n = v * 100
  return `${n > 0 ? '+' : ''}${n.toFixed(1)}%`
}
function lookup(map: Record<string, string>, key: string | null | undefined, fallback: string): string {
  return tr(map[key ?? ''] ?? fallback)
}
function catLabel(c?: LossCostCategory | null): string {
  return c ? tr(catKey[c] ?? 'oeeLossCost.cat.other') : '—'
}
function catTag(c?: LossCostCategory | null): TagType {
  return c ? catTagMap[c] ?? 'info' : 'info'
}
function attrLabel(a?: string | null): string {
  return lookup(attrKey, a, 'oeeLossCost.attr.auto')
}
function rateBasisLabel(b?: string | null): string {
  return lookup(rateBasisKey, b, 'oeeLossCost.rateBasis.none')
}
function gapLabel(g: LossCostGap): string {
  const text = tr(gapKey[g.code] ?? 'oeeLossCost.gap.unknown')
  return g.lineName ? `${g.lineName}: ${text}` : text
}
function gapText(code: string): string {
  return tr(gapKey[code] ?? 'oeeLossCost.gap.unknown')
}
function reasonLabel(r: { reasonName?: string | null; reasonCode?: string | null; key: string; category: LossCostCategory }): string {
  if (r.reasonName) return r.reasonCode ? `${r.reasonName} (${r.reasonCode})` : r.reasonName
  if (r.key === 'speed') return tr('oeeLossCost.cat.speedLoss')
  return catLabel(r.category)
}
function causeTitle(c: LossCostTopCause): string {
  return c.reasonName ? `${catLabel(c.category)} · ${c.reasonName}` : catLabel(c.category)
}

function analysisParams(): Record<string, unknown> {
  const p: Record<string, unknown> = {}
  if (range.value) {
    p.from = range.value[0].getTime()
    p.to = range.value[1].getTime()
  }
  if (filters.lineId) p.lineId = filters.lineId
  if (filters.productId) p.productId = filters.productId
  if (compareRange.value) {
    p.compareFrom = compareRange.value[0].getTime()
    p.compareTo = compareRange.value[1].getTime()
  }
  return p
}

async function loadAnalysis() {
  try {
    report.value = await oeeLossCostApi.analysis(analysisParams())
  } catch (e) {
    error.value = errorMessage(e)
  }
}
async function loadInsights() {
  try {
    insights.value = await oeeLossCostApi.insights(filters.lineId ? { lineId: filters.lineId } : {})
  } catch (e) {
    error.value = errorMessage(e)
  }
}
async function loadProjects() {
  try {
    projects.value = await oeeLossCostApi.projects()
  } catch (e) {
    error.value = errorMessage(e)
  }
}
async function loadRecovery() {
  try {
    const params: { days: number; threshold: number; lineId?: number } = { days: recoveryDays.value, threshold: recoveryThreshold }
    if (filters.lineId) params.lineId = filters.lineId
    recovery.value = await oeeLossCostApi.repairRecovery(params)
  } catch (e) {
    error.value = errorMessage(e)
  }
}
async function loadReports() {
  if (!canConfigure.value) return
  try {
    reports.value = await oeeLossCostApi.reports()
  } catch (e) {
    error.value = errorMessage(e)
  }
}
async function loadMeta() {
  try {
    const [ls, ps] = await Promise.all([oeeApi.lines(), oeeApi.products()])
    lines.value = ls
    products.value = ps
  } catch (e) {
    error.value = errorMessage(e)
  }
}
async function loadAll() {
  loading.value = true
  error.value = ''
  try {
    await Promise.all([loadAnalysis(), loadInsights(), loadProjects(), loadRecovery(), loadReports()])
  } finally {
    loading.value = false
  }
}

// ---- 成本配置 ----
interface RateDraft {
  lineId?: number
  productId?: number
  unitContributionMargin?: number
  unitScrapCost?: number
  unitRejectCost?: number
  note?: string
}
interface RuleDraft {
  reasonCode?: string
  reasonKeyword?: string
  category: LossCostCategory
  note?: string
}
interface ConfigForm {
  currency: string
  defaultUnitContributionMargin?: number
  defaultUnitScrapCost?: number
  defaultUnitRejectCost?: number
  rates: RateDraft[]
  attributionRules: RuleDraft[]
}
const configVisible = ref(false)
const configSaving = ref(false)
const configRevision = ref(1)
const configMeta = ref('')
const configForm = reactive<ConfigForm>({
  currency: 'CNY',
  defaultUnitContributionMargin: undefined,
  defaultUnitScrapCost: undefined,
  defaultUnitRejectCost: undefined,
  rates: [],
  attributionRules: []
})

async function openConfig() {
  try {
    const cfg = await oeeLossCostApi.config()
    configForm.currency = cfg.currency
    configForm.defaultUnitContributionMargin = cfg.defaultUnitContributionMargin ?? undefined
    configForm.defaultUnitScrapCost = cfg.defaultUnitScrapCost ?? undefined
    configForm.defaultUnitRejectCost = cfg.defaultUnitRejectCost ?? undefined
    configForm.rates = (cfg.rates ?? []).map((r) => ({
      lineId: r.lineId ?? undefined,
      productId: r.productId ?? undefined,
      unitContributionMargin: r.unitContributionMargin ?? undefined,
      unitScrapCost: r.unitScrapCost ?? undefined,
      unitRejectCost: r.unitRejectCost ?? undefined,
      note: r.note ?? ''
    }))
    configForm.attributionRules = (cfg.attributionRules ?? []).map((r) => ({
      reasonCode: r.reasonCode ?? '',
      reasonKeyword: r.reasonKeyword ?? '',
      category: r.category ?? 'Other',
      note: r.note ?? ''
    }))
    configRevision.value = cfg.revision
    configMeta.value = cfg.updatedTs ? `${formatTime(cfg.updatedTs)}${cfg.updatedBy ? ` · ${cfg.updatedBy}` : ''}` : ''
    configVisible.value = true
  } catch (e) {
    ElMessage.error(errorMessage(e))
  }
}
function addRate() {
  configForm.rates.push({ lineId: undefined, productId: undefined, unitContributionMargin: undefined, unitScrapCost: undefined, unitRejectCost: undefined, note: '' })
}
function addRule() {
  configForm.attributionRules.push({ reasonCode: '', reasonKeyword: '', category: 'Other', note: '' })
}
function trimmed(v?: string): string | null {
  const s = v?.trim()
  return s ? s : null
}
async function saveConfig() {
  configSaving.value = true
  try {
    const body: LossCostConfig = {
      currency: configForm.currency,
      defaultUnitContributionMargin: configForm.defaultUnitContributionMargin ?? null,
      defaultUnitScrapCost: configForm.defaultUnitScrapCost ?? null,
      defaultUnitRejectCost: configForm.defaultUnitRejectCost ?? null,
      rates: configForm.rates.map((r) => ({
        lineId: r.lineId ?? null,
        productId: r.productId ?? null,
        unitContributionMargin: r.unitContributionMargin ?? null,
        unitScrapCost: r.unitScrapCost ?? null,
        unitRejectCost: r.unitRejectCost ?? null,
        note: trimmed(r.note)
      })),
      attributionRules: configForm.attributionRules.map((r) => ({
        reasonCode: trimmed(r.reasonCode),
        reasonKeyword: trimmed(r.reasonKeyword),
        category: r.category,
        note: trimmed(r.note)
      })),
      revision: configRevision.value,
      updatedTs: 0,
      updatedBy: null
    }
    const saved = await oeeLossCostApi.saveConfig(body)
    configRevision.value = saved.revision
    ElMessage.success(tr('oeeLossCost.config.saved'))
    configVisible.value = false
    await loadAll()
  } catch (e) {
    ElMessage.error(errorMessage(e))
  } finally {
    configSaving.value = false
  }
}

// ---- 改善项目 ----
interface ProjectForm {
  name: string
  type: ImprovementProjectType
  status: ImprovementProjectStatus
  lineId?: number
  deviceName: string
  description: string
  baselineRange: [Date, Date] | null
  afterRange: [Date, Date] | null
  investmentAmount: number
}
const projectVisible = ref(false)
const projectSaving = ref(false)
const editingProjectId = ref<number | null>(null)
const projectForm = reactive<ProjectForm>({
  name: '',
  type: 'retrofit',
  status: 'planned',
  lineId: undefined,
  deviceName: '',
  description: '',
  baselineRange: null,
  afterRange: null,
  investmentAmount: 0
})
function openProject(p?: ImprovementEvaluation) {
  editingProjectId.value = p?.projectId ?? null
  if (p) {
    projectForm.name = p.name
    projectForm.type = p.type
    projectForm.status = p.status
    projectForm.lineId = p.lineId
    projectForm.deviceName = p.deviceName ?? ''
    projectForm.description = p.description ?? ''
    projectForm.baselineRange = [new Date(p.baselineFrom), new Date(p.baselineTo)]
    projectForm.afterRange = [new Date(p.afterFrom), new Date(p.afterTo)]
    projectForm.investmentAmount = p.investmentAmount
  } else {
    projectForm.name = ''
    projectForm.type = 'retrofit'
    projectForm.status = 'planned'
    projectForm.lineId = undefined
    projectForm.deviceName = ''
    projectForm.description = ''
    projectForm.baselineRange = null
    projectForm.afterRange = null
    projectForm.investmentAmount = 0
  }
  projectVisible.value = true
}
async function saveProject() {
  if (!projectForm.name.trim()) {
    ElMessage.warning(tr('oeeLossCost.project.form.nameRequired'))
    return
  }
  if (!projectForm.lineId) {
    ElMessage.warning(tr('oeeLossCost.project.form.lineRequired'))
    return
  }
  if (!projectForm.baselineRange || !projectForm.afterRange) {
    ElMessage.warning(tr('oeeLossCost.project.form.rangeRequired'))
    return
  }
  projectSaving.value = true
  try {
    const body: ImprovementProjectInput = {
      name: projectForm.name.trim(),
      type: projectForm.type,
      lineId: projectForm.lineId,
      deviceId: null,
      deviceName: trimmed(projectForm.deviceName),
      description: trimmed(projectForm.description),
      baselineFrom: projectForm.baselineRange[0].getTime(),
      baselineTo: projectForm.baselineRange[1].getTime(),
      afterFrom: projectForm.afterRange[0].getTime(),
      afterTo: projectForm.afterRange[1].getTime(),
      investmentAmount: projectForm.investmentAmount ?? 0,
      status: projectForm.status,
      completedTs: null
    }
    if (editingProjectId.value == null) await oeeLossCostApi.createProject(body)
    else await oeeLossCostApi.updateProject(editingProjectId.value, body)
    ElMessage.success(tr('oeeLossCost.project.saved'))
    projectVisible.value = false
    await Promise.all([loadProjects(), loadInsights()])
  } catch (e) {
    ElMessage.error(errorMessage(e))
  } finally {
    projectSaving.value = false
  }
}
async function removeProject(p: ImprovementEvaluation) {
  try {
    await ElMessageBox.confirm(tr('oeeLossCost.project.deleteConfirm', [p.name]), tr('oeeLossCost.project.deleteTitle'), { type: 'warning' })
  } catch {
    return
  }
  try {
    await oeeLossCostApi.removeProject(p.projectId)
    ElMessage.success(tr('oeeLossCost.project.deleted'))
    await Promise.all([loadProjects(), loadInsights()])
  } catch (e) {
    ElMessage.error(errorMessage(e))
  }
}

// ---- 月度报告 ----
const reportMonth = ref('')
const generating = ref(false)
const reportVisible = ref(false)
const reportLoading = ref(false)
const reportDetail = ref<ImprovementReportRecord | null>(null)
async function loadReportsSafe() {
  await loadReports()
}
async function generateReport() {
  generating.value = true
  try {
    const rec = await oeeLossCostApi.generateReport(reportMonth.value || undefined)
    ElMessage.success(tr('oeeLossCost.reports.generated'))
    reportMonth.value = ''
    await loadReports()
    reportDetail.value = rec
    reportVisible.value = true
  } catch (e) {
    ElMessage.error(errorMessage(e))
  } finally {
    generating.value = false
  }
}
async function openReport(month: string) {
  reportLoading.value = true
  try {
    reportDetail.value = await oeeLossCostApi.report(month)
    reportVisible.value = true
  } catch (e) {
    ElMessage.error(errorMessage(e))
  } finally {
    reportLoading.value = false
  }
}
async function copyMarkdown() {
  if (!reportDetail.value) return
  try {
    await navigator.clipboard.writeText(reportDetail.value.markdown)
    ElMessage.success(tr('oeeLossCost.reports.copied'))
  } catch {
    ElMessage.warning(tr('oeeLossCost.reports.copyFailed'))
  }
}

onMounted(async () => {
  await loadMeta()
  await loadAll()
})

// 保留给模板与调试用的引用，避免未使用告警。
void loadReportsSafe
</script>

<style scoped>
.loss-cost-page .toolbar-copy h3 { margin: 0 0 4px; }
.insight-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(220px, 1fr)); gap: 12px; margin: 12px 0; }
.insight-card { display: flex; flex-direction: column; gap: 4px; padding: 12px; border: 1px solid var(--el-border-color-lighter); border-radius: 6px; }
.insight-card .label { margin: 0; font-weight: 600; }
.insight-main { font-size: 16px; }
.device-rank { margin: 0; padding-left: 18px; display: flex; flex-direction: column; gap: 2px; }
.loss-section { margin-top: 16px; }
.split-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(420px, 1fr)); gap: 16px; }
.total-bar { display: flex; flex-wrap: wrap; align-items: center; gap: 16px; padding: 8px 12px; margin-top: 8px; background: var(--el-fill-color-light); border-radius: 4px; }
.gap-list { margin: 4px 0 0; padding-left: 18px; }
.expand-body { padding: 4px 12px; font-size: 12px; line-height: 1.8; }
.expand-body p { margin: 0; }
.config-head { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; margin-bottom: 8px; }
.report-actions { display: flex; justify-content: flex-end; margin-bottom: 8px; }
.report-markdown { max-height: 60vh; overflow: auto; padding: 12px; background: var(--el-fill-color-light); border-radius: 4px; white-space: pre-wrap; word-break: break-word; font-size: 12px; line-height: 1.6; }
</style>