<template>
  <div class="page">
  <el-alert v-if="actionError" :title="actionError" type="error" :closable="false" show-icon data-test="report-action-error" />
  <div class="panel">
    <div class="toolbar">
      <h3>{{ $t('ux.reports.business') }}</h3><span class="spacer" />
      <router-link to="/reports"><el-button data-test="business-statistics-link">{{ $t('ux.reports.statistics') }}</el-button></router-link>
      <el-button :loading="loading" @click="refresh()">{{ $t('reportCenterView.refresh') }}</el-button>
    </div>
    <p class="tiny muted">{{ $t('ux.reports.businessHint') }}</p>
      <ShiftTimeZoneBar readonly />
    <el-radio-group v-model="centerTab" :aria-label="$t('ux.reports.business')" data-test="report-center-tabs">
      <el-radio-button value="archives" data-test="report-center-archives">{{ $t('ux.reports.archives') }}</el-radio-button>
      <el-radio-button value="templates" data-test="report-center-templates">{{ $t('ux.reports.templates') }}</el-radio-button>
    </el-radio-group>
    <el-alert v-if="readError" :title="readError" type="error" :closable="false" show-icon data-test="report-center-error" />
    <el-alert v-if="areasError" :title="areasError" type="error" :closable="false" show-icon data-test="report-areas-error" />
  </div>
  <div v-if="centerTab === 'templates'" class="panel" style="margin-top: 12px">
    <div class="toolbar">
      <h3>{{ $t('reportCenterView.templatesTitle') }}</h3>
      <el-tooltip :content="$t('reportCenterView.shiftDailyMonthlyTemplatesGranted')" placement="bottom-start" :show-after="200">
        <el-icon class="info-icon"><InfoFilled /></el-icon>
      </el-tooltip>
      <span class="spacer" />
      <el-button v-if="configurableAreas.length" type="primary" data-test="report-template-new" @click="open(null)">{{ $t('reportCenterView.newReportTemplate') }}</el-button>
    </div>
    <el-alert v-if="tagsError && !editor" :title="tagsError" type="error" :closable="false" show-icon data-test="report-tags-error" />
    <el-alert v-if="jobsError && !editor" :title="jobsError" type="error" :closable="false" show-icon data-test="report-jobs-error" />
    <el-alert v-if="channelsError && !editor" :title="channelsError" type="error" :closable="false" show-icon data-test="report-channels-error" />
    <el-table :data="templates" v-loading="loading" row-key="id" data-test="report-template-table">
      <template #empty>
        <el-empty :description="readError || $t('reportCenterView.noReportTemplatesYet')" :image-size="72">
          <el-button v-if="configurableAreas.length && !readError" type="primary" @click="open(null)">{{ $t('reportCenterView.newReportTemplate') }}</el-button>
        </el-empty>
      </template>
      <el-table-column :label="$t('reportCenterView.template')" min-width="180" show-overflow-tooltip><template #default="{ row }"><strong>{{ row.name }}</strong>
        <div class="tiny muted">{{ $t('reportCenterView.revision', [periodLabels[row.period as ReportPeriod], areaName(row.areaId), row.revision]) }}</div></template></el-table-column>
      <el-table-column :label="$t('reportCenterView.column')" min-width="240" show-overflow-tooltip><template #default="{ row }"><span class="tiny">{{ row.columns.map((c: ReportColumn) => c.title).join('、') }}</span></template></el-table-column>
      <el-table-column :label="$t('reportCenterView.scheduleEmail')" min-width="160" show-overflow-tooltip><template #default="{ row }"><span class="tiny">{{ row.scheduleEnabled ? $t('reportCenterView.minAfterPeriodEnd', [row.scheduleDelayMin]) : $t('reportCenterView.manual') }}</span>
        <div class="tiny muted">{{ row.emailChannelId ? row.emailRecipients : $t('reportCenterView.doNotSend') }}</div></template></el-table-column>
      <el-table-column :label="$t('reportCenterView.actions')" width="300"><template #default="{ row }">
        <el-button link :data-test="`report-records-${row.id}`" @click="selectTemplate(row)">{{ $t('reportCenterView.history') }}</el-button>
        <el-button v-if="canEditArea(row.areaId)" link type="primary" :loading="generating === row.id" :disabled="generating !== null && generating !== row.id" :data-test="`report-generate-${row.id}`" @click="generate(row)">{{ $t('reportCenterView.generatePreviousPeriod') }}</el-button>
        <el-button v-if="canEditArea(row.areaId)" link @click="open(row)">{{ $t('reportCenterView.edit') }}</el-button>
        <el-button v-if="canEditArea(row.areaId)" link :data-test="`report-duplicate-${row.id}`" @click="duplicate(row)">{{ $t('reportCenterView.copyTemplate') }}</el-button>
        <el-button v-if="canEditArea(row.areaId)" link type="danger" @click="remove(row)">{{ $t('reportCenterView.delete') }}</el-button></template></el-table-column>
    </el-table>
  </div>

  <div v-if="centerTab === 'archives'" class="panel" style="margin-top: 12px">
    <div class="toolbar"><h3>{{ $t('reportCenterView.archivedReports') }}</h3><span class="hint">{{ selected ? $t('reportCenterView.template2', [selected.name]) : $t('ux.reports.allArchives') }}</span><span class="spacer" />
      <el-select
        :model-value="selected?.id" clearable filterable :placeholder="$t('ux.reports.templateFilter')"
        :aria-label="$t('ux.reports.templateFilter')" data-test="report-archive-template" style="width: 240px"
        @change="filterArchives">
        <el-option v-for="template in templates" :key="template.id" :value="template.id" :label="template.name" />
      </el-select>
      <el-button v-if="selected" link @click="selectTemplate(null)">{{ $t('reportCenterView.showAll') }}</el-button></div>
    <el-table v-loading="loading" :data="runs" row-key="id" :empty-text="readError && !runs.length ? readError : $t('reportCenterView.noArchivedReportsYet')" data-test="report-run-table">
      <el-table-column :label="$t('reportCenterView.historyReports')" min-width="200" show-overflow-tooltip><template #default="{ row }"><strong>{{ row.templateName }}</strong> <el-tag class="tag-quiet" :type="undefined" size="small">v{{ row.version }}</el-tag>
        <div class="tiny muted">{{ $t('reportCenterView.templateRevision', [row.periodKey, row.templateRevision]) }}</div></template></el-table-column>
      <el-table-column :label="$t('reportCenterView.generate')" min-width="200" show-overflow-tooltip><template #default="{ row }"><span class="tiny">{{ formatTime(row.generatedTs) }} · {{ triggerLabels[row.trigger] ?? row.trigger }} · {{ row.generatedBy }}</span>
        <el-tag v-if="row.purgedTs" size="small" type="info">{{ $t('reportCenterView.fileDeletedByRetentionPolicy') }}</el-tag>
        <div class="tiny muted mono">SHA256 {{ row.pdfSha256.slice(0, 12) }}…</div></template></el-table-column>
      <el-table-column :label="$t('reportCenterView.signatureApproval')" width="150"><template #default="{ row }">
        <el-tag v-if="row.signed" class="tag-quiet" size="small" :data-test="`report-signed-${row.id}`">{{ $t('reportCenterView.signed2') }}</el-tag>
        <el-tooltip v-else :content="row.signatureError ?? $t('reportCenterView.signingWasNotEnabledWhen')"><el-tag size="small" type="warning">{{ $t('reportCenterView.unsigned') }}</el-tag></el-tooltip>
        <div>
          <el-tag
            size="small" :class="{ 'tag-quiet': (row.approvalStatus ?? 'none') === 'approved' }"
            :type="statusTypes[(row.approvalStatus ?? 'none') as ApprovalStatus]" :data-test="`report-approval-${row.id}`">{{ statusLabels[(row.approvalStatus ?? 'none') as ApprovalStatus] }}</el-tag>
        </div>
        </template>
        </el-table-column>
      <el-table-column :label="$t('reportCenterView.actions')" width="260"><template #default="{ row }">
        <el-button link type="primary" :data-test="`report-view-${row.id}`" @click="preview(row)">{{ $t('reportCenterView.view') }}</el-button>
        <el-button link :disabled="!!row.purgedTs" @click="download(row, 'xlsx')">Excel</el-button>
        <el-button link :disabled="!!row.purgedTs" @click="download(row, 'pdf')">PDF</el-button>
        <el-button link :data-test="`report-verify-${row.id}`" @click="openVerify(row)">{{ $t('reportCenterView.verifySign') }}</el-button></template></el-table-column>
    </el-table>
    <div v-if="runsMore" class="toolbar">
      <span class="tiny muted" data-test="report-archive-limit">{{ $t('designReview2.archiveLimit', [200]) }}</span>
      <el-button :loading="runsLoadingOlder" data-test="report-archive-older" @click="loadOlderRuns">{{ $t('designReview2.loadOlder') }}</el-button>
    </div>
  </div>

  <el-dialog v-model="viewer" :title="table?.title ?? $t('reportCenterView.historyReports')" width="960px">
    <div v-if="previewLoading" v-loading="true" style="min-height: 100px" data-test="report-preview-loading" />
    <el-alert v-if="previewError" :title="previewError" type="error" :closable="false" show-icon data-test="report-preview-error" />
    <el-alert v-if="table?.coverage?.incomplete" :title="coverageCaption(table)" type="warning" :closable="false" show-icon data-test="report-preview-incomplete" style="margin-bottom: 8px" />
    <div v-if="table?.gaps?.length" class="report-gaps" data-test="report-preview-gaps" style="margin-bottom: 8px">
      <strong>{{ $t('reportGaps.title') }}</strong>
      <ul>
        <li v-for="(gap, index) in table.gaps" :key="index">
          {{ gapKindLabel(gap.kind) }} · {{ gap.tagId ? ('#' + gap.tagId) : '' }} {{ gap.detail || '' }}
        </li>
      </ul>
    </div>
    <el-table v-if="table" :data="[...table.rows, { ...table.summary, label: $t('designReview2.reportSummary'), summary: true }]" size="small" max-height="520"
      :row-class-name="summaryRowClass" data-test="report-preview">
      <el-table-column prop="label" :label="$t('reportCenterView.period2')" width="140" fixed show-overflow-tooltip />
      <el-table-column v-for="(c, i) in table.columns" :key="c.key" :label="c.unit ? `${c.title} (${c.unit})` : c.title" min-width="110" show-overflow-tooltip>
        <template #default="{ row }">{{ reportCell(row.values[i], c.decimals) }}</template></el-table-column>
    </el-table>
  </el-dialog>

  <el-dialog
    v-model="verifier"
    :title="verifyRun ? $t('reportCenterView.signatureVerificationV', [verifyRun.templateName, verifyRun.periodKey, verifyRun.version]) : $t('reportCenterView.signatureVerification')"
    width="820px" :close-on-click-modal="!signing" :close-on-press-escape="!signing" :show-close="!signing"
    data-test="report-verify-dialog">
    <div v-if="verifyLoading" v-loading="true" style="min-height: 100px" data-test="report-verify-loading" />
    <el-alert v-if="verifyError" :title="verifyError" type="error" :closable="false" show-icon data-test="report-verify-error" />
    <template v-if="verification">
      <el-alert :type="verification.ok ? 'success' : 'error'" :closable="false" data-test="report-verify-result"
        :title="verification.ok ? $t('reportCenterView.verifiedFileIntactSignatureValid') : verification.signed ? $t('reportCenterView.verificationFailedFileSignatureRecord') : $t('reportCenterView.reportUnsignedGeneratedBeforeSigning')" />
      <el-alert v-if="signBlockReason && !verifyLoading" :title="signBlockReason" type="warning" :closable="false" show-icon data-test="report-sign-blocked" style="margin-top: 8px" />
      <div v-if="verifyCoverage && !verifyLoading" class="tiny muted" data-test="report-sign-coverage" style="margin-top: 6px">{{ coverageCaption(verifyCoverage) }}</div>
      <div class="tiny muted" style="margin: 8px 0">{{ $t('reportCenterView.signingCertificateFingerprint', [verification.signerSubject ?? '—']) }} <span class="mono">{{ verification.signerThumbprint ?? '—' }}</span>
        <span v-if="verification.signedTs"> {{ $t('reportCenterView.signed', [formatTime(verification.signedTs)]) }}</span>
        <span v-if="verification.signerThumbprint && verification.currentThumbprint !== verification.signerThumbprint"> {{ $t('reportCenterView.notCurrentCertificateCertificateReplaced') }}</span></div>
      <el-table :data="verification.files" size="small">
        <el-table-column prop="format" :label="$t('reportCenterView.file')" width="70" show-overflow-tooltip />
        <el-table-column label="SHA256" width="90" show-overflow-tooltip>
          <template #default="{ row }">
            <el-tag size="small" :type="row.hashOk ? 'success' : 'danger'">{{ row.hashOk ? $t('reportCenterView.match') : row.exists ? $t('reportCenterView.mismatch') : $t('reportCenterView.missing') }}</el-tag>
          </template>
        </el-table-column>
        <el-table-column :label="$t('reportCenterView.digitalSignature')" min-width="220" show-overflow-tooltip><template #default="{ row }"><el-tag size="small" :type="row.signature.valid ? 'success' : 'danger'">{{ row.signature.valid ? $t('reportCenterView.valid') : row.signature.error }}</el-tag>
          <span v-if="row.signature.valid" class="tiny muted">
            {{ row.signature.selfSigned ? $t('reportCenterView.selfSignedCertificate') : row.signature.chainTrusted ? $t('reportCenterView.certificateChainTrusted') : $t('reportCenterView.certificateChainNotTrusted') }}
          </span></template></el-table-column>
        <el-table-column label="" width="90"><template #default="{ row }"><el-button link :disabled="!verification.signed" @click="downloadSignature(row.format)">{{ $t('reportCenterView.downloadP7s') }}</el-button></template></el-table-column>
      </el-table>
      <div class="toolbar" style="margin-top: 8px"><span class="tiny">{{ $t('reportCenterView.verifyExternalCopy') }}</span>
        <input type="file" accept=".pdf,.xlsx" :disabled="signing" data-test="report-verify-file" @change="verifyUpload" />
        <el-icon v-if="fileChecking" class="is-loading" aria-hidden="true"><Loading /></el-icon>
        <el-tag v-if="uploadResult" size="small" :type="uploadResult.ok ? 'success' : 'danger'" data-test="report-verify-file-result">{{ uploadResult.ok ? $t('reportCenterView.matchesArchiveSignatureValid', [uploadResult.matched]) : $t('reportCenterView.doesNotMatchArchiveInvalid') }}</el-tag></div>
      <el-alert v-if="fileError" :title="fileError" type="error" :closable="false" show-icon data-test="report-verify-file-error" />

      <h4 style="margin: 12px 0 6px">{{ $t('reportCenterView.electronicSignature') }} <el-tag size="small" :class="{ 'tag-quiet': verification.status === 'approved' }" :type="statusTypes[verification.status]">{{ statusLabels[verification.status] }}</el-tag></h4>
      <el-table :data="verification.approvals" size="small" :empty-text="$t('reportCenterView.noSignaturesYet')" data-test="report-approval-table">
        <el-table-column :label="$t('reportCenterView.steps')" width="110" show-overflow-tooltip>
          <template #default="{ row }">{{ row.approval.step === 'review' ? $t('reportCenterView.review') : $t('reportCenterView.approve') }}{{ row.approval.decision === 'rejected' ? $t('reportCenterView.rejected') : '' }}</template>
        </el-table-column>
        <el-table-column :label="$t('reportCenterView.signer')" width="120" show-overflow-tooltip><template #default="{ row }">{{ row.approval.displayName || row.approval.userName }}</template></el-table-column>
        <el-table-column :label="$t('reportCenterView.reason')" min-width="180" show-overflow-tooltip><template #default="{ row }">{{ row.approval.reason }}</template></el-table-column>
        <el-table-column :label="$t('reportCenterView.time')" width="160" show-overflow-tooltip><template #default="{ row }">{{ formatTime(row.approval.ts) }}</template></el-table-column>
        <el-table-column :label="$t('reportCenterView.verify')" width="80" show-overflow-tooltip>
          <template #default="{ row }">
            <el-tag size="small" :type="row.ok ? 'success' : 'danger'">{{ row.ok ? $t('reportCenterView.valid') : $t('reportCenterView.invalid') }}</el-tag>
          </template>
        </el-table-column>
      </el-table>
      <el-form v-if="nextStep" :disabled="signing" label-width="80px" style="margin-top: 10px" data-test="report-sign-form" @submit.prevent>
        <el-form-item :label="nextStep === 'review' ? $t('reportCenterView.review') : $t('reportCenterView.approve')">
          <el-radio-group v-model="signForm.decision"><el-radio value="approved">{{ $t('reportCenterView.passed') }}</el-radio><el-radio value="rejected">{{ $t('reportCenterView.reject') }}</el-radio></el-radio-group></el-form-item>
        <el-form-item :label="$t('reportCenterView.reason')" required><el-input v-model="signForm.reason" maxlength="500" data-test="report-sign-reason" /></el-form-item>
        <el-form-item :label="$t('reportCenterView.password')" required><el-input v-model="signForm.password" type="password" show-password autocomplete="current-password" data-test="report-sign-password" /></el-form-item>
        <el-alert v-if="signError" :title="signError" type="error" :closable="false" />
        <el-button type="primary" :loading="signing" data-test="report-sign-submit" @click="submitSign()">{{ $t('reportCenterView.sign', [nextStep === 'review' ? $t('reportCenterView.review') : $t('reportCenterView.approve')]) }}</el-button>
        <span class="tiny muted"> {{ $t('reportCenterView.signingRequiresReEnteringYour') }}</span>
      </el-form>
    </template>
  </el-dialog>

  <el-dialog v-model="editor" :title="editing === null ? $t('reportCenterView.newReportTemplate') : $t('reportCenterView.editReportTemplate')" width="980px" :close-on-click-modal="false" :before-close="editDialog.beforeClose">
    <el-alert v-if="mutationError" :title="mutationError" type="error" :closable="false" data-test="report-template-error" />
    <el-alert v-if="tagsError" :title="tagsError" type="error" :closable="false" show-icon data-test="report-editor-tags-error" />
    <el-alert v-if="jobsError" :title="jobsError" type="error" :closable="false" show-icon data-test="report-editor-jobs-error" />
    <el-alert v-if="channelsError" :title="channelsError" type="error" :closable="false" show-icon data-test="report-editor-channels-error" />
    <el-form label-width="110px" :disabled="saving" @submit.prevent>
      <el-row :gutter="12">
        <el-col :span="12"><el-form-item :label="$t('reportCenterView.name')" required><el-input v-model="form.name" maxlength="80" data-test="report-template-name" /></el-form-item></el-col>
        <el-col :span="6"><el-form-item :label="$t('reportCenterView.period')"><el-select v-model="form.period" data-test="report-template-period"><el-option v-for="(label, key) in periodLabels" :key="key" :value="key" :label="label" /></el-select></el-form-item></el-col>
        <el-col :span="6"><el-form-item :label="$t('reportCenterView.area')" label-width="60px"><el-select v-model="form.areaId" data-test="report-template-area"><el-option v-for="a in configurableAreas" :key="a.id" :value="a.id" :label="a.name" /></el-select></el-form-item></el-col>
        <el-col v-if="form.period === 'Shift'" :span="12"><el-form-item :label="$t('reportCenterView.shiftStart')"><el-input v-model="form.shiftStarts" placeholder="08:00,20:00" /></el-form-item></el-col>
        <el-col :span="6"><el-form-item :label="$t('reportCenterView.scheduledGeneration')"><el-switch v-model="form.scheduleEnabled" /></el-form-item></el-col>
        <el-col v-if="form.scheduleEnabled" :span="6"><el-form-item :label="$t('reportCenterView.delayMin')" label-width="80px"><el-input-number v-model="form.scheduleDelayMin" :min="0" :max="1440" controls-position="right" /></el-form-item></el-col>
        <el-col :span="12">
          <el-form-item :label="$t('reportCenterView.emailChannel')">
            <el-select v-model="form.emailChannelId" clearable :placeholder="$t('reportCenterView.doNotSend')" data-test="report-email-channel">
              <el-option v-for="c in emailChannels" :key="c.id" :value="c.id" :label="c.name" />
            </el-select>
          </el-form-item>
        </el-col>
        <el-col v-if="form.emailChannelId" :span="12"><el-form-item :label="$t('reportCenterView.recipients')"><el-input v-model="form.emailRecipients" :placeholder="$t('reportCenterView.separatedBySemicolonsCommas')" /></el-form-item></el-col>
      </el-row>
      <el-form-item :label="$t('reportCenterView.column')">
        <div style="width: 100%">
          <div v-for="(c, i) in form.columns" :key="i" class="col-row" :data-test="`report-column-${i}`">
            <el-input v-model="c.key" :placeholder="$t('reportCenterView.key')" style="width: 90px" />
            <el-input v-model="c.title" :placeholder="$t('reportCenterView.title')" style="width: 120px" />
            <el-select v-model="c.kind" style="width: 120px" :data-test="`report-column-kind-${i}`"><el-option v-for="(label, key) in kindLabels" :key="key" :value="key" :label="label" /></el-select>
            <el-select v-if="c.kind.startsWith('Tag')" v-model="c.tagId" filterable :placeholder="$t('reportCenterView.tags')" style="width: 180px" :data-test="`report-column-tag-${i}`"><el-option v-for="t in tags" :key="t.id" :value="t.id" :label="`#${t.id} · ${t.name}`" /></el-select>
            <template v-if="c.kind === 'CalcSnapshot'"><el-select v-model="c.jobId" :placeholder="$t('reportCenterView.calculationJobs')" style="width: 140px" :data-test="`report-column-job-${i}`"><el-option v-for="j in jobs" :key="j.job.id" :value="j.job.id" :label="j.job.name" /></el-select>
              <el-input v-model="c.output" :placeholder="$t('reportCenterView.outputName')" style="width: 90px" /></template>
            <el-select v-if="c.kind === 'AlarmCount'" v-model="c.minLevel" clearable :placeholder="$t('reportCenterView.minimumLevel')" style="width: 110px">
              <el-option :value="0" :label="$t('reportCenterView.hint')" />
              <el-option :value="1" :label="$t('reportCenterView.warning')" />
              <el-option :value="2" :label="$t('reportCenterView.critical')" />
            </el-select>
            <el-select v-if="c.kind === 'AlarmKpi'" v-model="c.output" :placeholder="$t('alarmAnalytics.chooseMetric')" style="width: 180px" :data-test="`report-kpi-metric-${i}`"><el-option v-for="m in alarmKpiMetrics" :key="m" :value="m" :label="$t(`alarmAnalytics.metric.${m}`)" /></el-select>
            <el-select v-if="c.kind === 'OeeKpi'" v-model="c.output" :placeholder="$t('oee.chooseMetric')" style="width: 180px" :data-test="`report-oee-metric-${i}`"><el-option v-for="m in oeeKpiMetrics" :key="m" :value="m" :label="$t(`oee.metric.${m}`)" /></el-select>
            <el-input v-if="c.kind === 'Formula'" v-model="c.formula" :placeholder="$t('reportCenterView.eGB')" style="width: 180px" />
            <el-input-number v-if="c.kind === 'TagSum'" v-model="c.factor" :step="0.1" :placeholder="$t('reportCenterView.factor')" controls-position="right" style="width: 100px" />
            <el-input-number v-model="c.decimals" :min="0" :max="6" controls-position="right" style="width: 80px" />
            <el-input v-model="c.unit" :placeholder="$t('reportCenterView.unit')" style="width: 70px" />
            <el-button link type="danger" @click="form.columns.splice(i, 1)">{{ $t('reportCenterView.remove') }}</el-button>
          </div>
          <el-button size="small" data-test="report-add-column" @click="addColumn()">{{ $t('reportCenterView.addColumn') }}</el-button>
          <el-button size="small" data-test="report-batch-columns" @click="openBatchColumns()">{{ $t('reportCenterView.batchAddTagColumns') }}</el-button>
          <el-button size="small" data-test="report-alarm-kpi-preset" @click="addAlarmKpiPreset()">{{ $t('alarmAnalytics.kpiPreset') }}</el-button>
          <el-button size="small" data-test="report-oee-kpi-preset" @click="addOeeKpiPreset()">{{ $t('oee.kpiPreset') }}</el-button>
          <div class="tiny muted">{{ $t('reportCenterView.differenceEndPeriodMinusStart') }}</div>
        </div>
      </el-form-item>
    </el-form>
    <template #footer><el-button @click="editDialog.close()">{{ $t('reportCenterView.cancel') }}</el-button><el-button type="primary" :loading="saving" data-test="report-template-save" @click="save()">{{ $t('reportCenterView.save') }}</el-button></template>
  </el-dialog>

  <el-dialog v-model="batchColumnsVisible" :title="$t('reportCenterView.batchAddTagColumns')" width="560px" data-test="report-batch-columns-dialog">
    <el-form label-width="90px" :disabled="saving">
      <el-form-item :label="$t('reportCenterView.tags')" required>
        <el-select v-model="batchColumnForm.tagIds" multiple filterable collapse-tags collapse-tags-tooltip style="width: 100%" data-test="report-batch-tags">
          <el-option v-for="tag in tags" :key="tag.id" :value="tag.id" :label="`#${tag.id} · ${tag.name}`" />
        </el-select>
      </el-form-item>
      <el-form-item :label="$t('reportCenterView.aggregationColumns')" required>
        <el-checkbox-group v-model="batchColumnForm.kinds" data-test="report-batch-kinds">
          <el-checkbox-button value="TagAvg">{{ kindLabels.TagAvg }}</el-checkbox-button>
          <el-checkbox-button value="TagMax">{{ kindLabels.TagMax }}</el-checkbox-button>
          <el-checkbox-button value="TagMin">{{ kindLabels.TagMin }}</el-checkbox-button>
        </el-checkbox-group>
      </el-form-item>
      <el-form-item :label="$t('reportCenterView.decimals')">
        <el-input-number v-model="batchColumnForm.decimals" :min="0" :max="6" />
      </el-form-item>
    </el-form>
    <p class="tiny muted">{{ $t('reportCenterView.columnsGeneratedEachSelectedTag') }}</p>
    <template #footer>
      <el-button @click="batchColumnsVisible = false">{{ $t('reportCenterView.cancel') }}</el-button>
      <el-button type="primary" :disabled="!canAddBatchColumns" data-test="report-batch-add" @click="addBatchColumns()">{{ $t('reportCenterView.addColumn') }}</el-button>
    </template>
  </el-dialog>
  </div>
</template>
<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, reactive, ref, watch } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import { InfoFilled, Loading } from '@element-plus/icons-vue'
import { reportCenterApi, type ApprovalStatus, type ReportCoverageData, type ReportVerification, type ReportColumn, type ReportColumnKind, type ReportPeriod, type ReportRun, type ReportTableData, type ReportTemplate, type ReportTemplateInput } from '../api/reports'
import { oeeKpiMetrics } from '../api/oee'
import { calcJobApi, type CalcJobInfo } from '../api/calcJobs'
import { areaApi, notificationApi, tagApi } from '../api'
import { continueFrom, errorMessage, errorText } from '../api/http'
import { formatTime } from '../utils'
import { can } from '../access/policies'
import { useAuthStore } from '../stores/auth'
import type { Area, NotificationChannel, Tag } from '../types'
import { readLastNumber, readLastText, rememberNumber, rememberText } from '../composables/lastChoice'
import { useEditDialog } from '../composables/useEditDialog'
import { tr } from '../i18n'
import ShiftTimeZoneBar from '../components/ShiftTimeZoneBar.vue'

const auth = useAuthStore()
const canConfigure = computed(() => can(auth.user, 'Configure'))
const canEditArea = (areaId: number) => can(auth.user, 'Configure', areaId)
const configurableAreas = computed(() => areas.value.filter((a) => canEditArea(a.id)))
const triggerLabels: Record<string, string> = { schedule: tr('reportCenterView.scheduled'), backfill: tr('reportCenterView.backfillAfterOutage'), manual: tr('reportCenterView.manual') }
const periodLabels: Record<ReportPeriod, string> = { Shift: tr('reportCenterView.shiftReport'), Day: tr('reportCenterView.dailyReport'), Month: tr('reportCenterView.monthlyReport') }
const kindLabels: Record<ReportColumnKind, string> = { TagAvg: tr('reportCenterView.average'), TagMax: tr('reportCenterView.maximum'), TagMin: tr('reportCenterView.minimum'), TagDiff: tr('reportCenterView.difference'), TagSum: tr('reportCenterView.accumulate'), CalcSnapshot: tr('reportCenterView.calculationSnapshot'), AlarmCount: tr('reportCenterView.alarmCount'), Formula: tr('reportCenterView.formula'), AlarmKpi: tr('alarmAnalytics.kpiColumn'), OeeKpi: tr('oee.kpiColumn') }
const alarmKpiMetrics = ['total', 'annunciated', 'perOperator10Min', 'perOperatorHour', 'peak10Min', 'floodPercent', 'floods', 'avgAckSec', 'medianAckSec', 'avgClearSec', 'medianClearSec', 'chatterEpisodes', 'fleeting', 'standing', 'stale', 'shelvedHours', 'suppressedHours', 'highPercent']
// 报警 KPI 预设：一键填入常用 EEMUA 191 指标列（可再增删）。
function addOeeKpiPreset(): void {
  for (const [m, decimals] of [['oee', 3], ['availability', 3], ['performance', 3], ['quality', 3], ['good', 0], ['scrapRate', 3]] as [string, number][]) {
    if (form.columns.some(c => c.kind === 'OeeKpi' && c.output === m)) continue
    form.columns.push({ key: m, title: tr(`oee.metric.${m}`), kind: 'OeeKpi', output: m, decimals, unit: '' })
  }
  if (!form.name) form.name = tr('oee.kpiPreset')
}
function addAlarmKpiPreset(): void {
  const preset: [string, number][] = [['annunciated', 0], ['perOperator10Min', 2], ['peak10Min', 0], ['floodPercent', 1], ['avgAckSec', 0], ['chatterEpisodes', 0], ['fleeting', 0], ['standing', 0], ['shelvedHours', 1], ['highPercent', 1]]
  for (const [m, decimals] of preset) {
    if (form.columns.some(c => c.kind === 'AlarmKpi' && c.output === m)) continue
    form.columns.push({ key: m, title: tr(`alarmAnalytics.metric.${m}`), kind: 'AlarmKpi', output: m, decimals, unit: '' })
  }
  if (!form.name) form.name = tr('alarmAnalytics.kpiPresetName')
}
const templates = ref<ReportTemplate[]>([]), runs = ref<ReportRun[]>([]), areas = ref<Area[]>([]), tags = ref<Tag[]>([]), jobs = ref<CalcJobInfo[]>([]), channels = ref<NotificationChannel[]>([])
const runsMore = ref(false), runsNext = ref<number | null>(null), runsLoadingOlder = ref(false)
const actionError = ref('')
const selected = ref<ReportTemplate | null>(null), loading = ref(false), saving = ref(false), readError = ref(''), areasError = ref(''), tagsError = ref(''), jobsError = ref(''), channelsError = ref(''), mutationError = ref(''), editor = ref(false), editing = ref<number | null>(null)
const centerTab = ref<'archives' | 'templates'>('archives')
const viewer = ref(false), table = ref<ReportTableData | null>(null), previewError = ref('')
const previewLoading = ref(false), verifyLoading = ref(false)
let previewSeq = 0, verifySeq = 0, uploadSeq = 0, refreshSeq = 0, disposed = false
const statusLabels: Record<ApprovalStatus, string> = { none: tr('reportCenterView.pendingReview'), reviewed: tr('reportCenterView.reviewedAwaitingApproval'), approved: tr('reportCenterView.approved'), rejected: tr('reportCenterView.rejected2') }
const statusTypes: Record<ApprovalStatus, 'info' | 'warning' | 'danger' | undefined> = { none: 'info', reviewed: 'warning', approved: undefined, rejected: 'danger' }
const verifier = ref(false), verifyRun = ref<ReportRun | null>(null), verification = ref<ReportVerification | null>(null), verifyError = ref('')
const verifyCoverage = ref<ReportTableData['coverage'] | null>(null), coverageError = ref('')
const uploadResult = ref<{ ok: boolean; matched: string | null } | null>(null), fileError = ref('')
const fileChecking = ref(false)
const signForm = reactive({ decision: 'approved' as 'approved' | 'rejected', reason: '', password: '' }), signing = ref(false), signError = ref('')
const signBlockReason = computed(() => {
  const v = verification.value
  if (!v?.ok) return ''
  if (coverageError.value) return coverageError.value
  if (!verifyCoverage.value) return tr('reportCenterView.coverageUnavailable')
  if (verifyCoverage.value.incomplete) return tr('reportCenterView.coverageIncompleteBlock')
  if (v.status === 'reviewed' && (!verifyRun.value || !canEditArea(verifyRun.value.areaId))) return tr('reportCenterView.approvePermissionRequired')
  return ''
})
const nextStep = computed<'review' | 'approve' | null>(() => {
  const v = verification.value
  if (!v || !v.ok || signBlockReason.value) return null
  return v.status === 'none' ? 'review' : v.status === 'reviewed' ? 'approve' : null
})
const empty = (): ReportTemplateInput => ({ name: '', period: 'Day', areaId: configurableAreas.value[0]?.id ?? areas.value[0]?.id ?? 1, shiftStarts: '08:00,20:00', columns: [], scheduleEnabled: false, scheduleDelayMin: 10, emailChannelId: null, emailRecipients: '', revision: 0 })
const form = reactive<ReportTemplateInput>(empty())
const editDialog = useEditDialog({ visible: editor, saving, snapshot: () => JSON.stringify(form) })
const batchColumnsVisible = ref(false)
const batchColumnForm = reactive<{ tagIds: number[]; kinds: ReportColumnKind[]; decimals: number }>({ tagIds: [], kinds: ['TagAvg', 'TagMax', 'TagMin'], decimals: 2 })
const canAddBatchColumns = computed(() => batchColumnForm.tagIds.length > 0 && batchColumnForm.kinds.length > 0)
const emailChannels = computed(() => channels.value.filter(c => c.type === 'Email'))
const areaName = (id: number) => areas.value.find(a => a.id === id)?.name ?? tr('reportCenterView.area2', [id])
const summaryRowClass = ({ row }: { row: { summary?: boolean } }) => row.summary ? 'report-summary-row' : ''
function gapKindLabel(kind: string): string {
  const key = ({ BadQuality: 'trendsView.gapBadQuality', Missing: 'trendsView.gapMissing', Rejected: 'trendsView.gapRejected', SpoolDropped: 'trendsView.gapSpoolDropped', Simulated: 'trendsGap.simulated' } as Record<string, string>)[kind]
  return key ? tr(key) : kind
}
function coverageCaption(current: ReportTableData | ReportCoverageData): string {
  const coverage: ReportCoverageData | null = 'ratio' in current ? current : current.coverage ?? null
  const ratio = coverage?.ratio ?? 0
  const percent = `${(ratio * 100).toFixed(1)}%`
  return `${tr('reportCenterView.coverage', [percent])} · ${tr('reportCenterView.dataIncomplete')}`
}
function reportCell(value: number | string | null | undefined, decimals: number): string {
  if (value == null || value === '') return '--'
  if (typeof value === 'string') return value
  return Number.isFinite(value) ? value.toFixed(decimals) : '--'
}

function loadCatalog<T>(load: Promise<T>, error: { value: string }, fallback: string, current: T, seq: number): Promise<T> {
  return load.then(list => { if (!disposed && seq === refreshSeq) error.value = ''; return list }).catch((reason) => { if (!disposed && seq === refreshSeq) error.value = errorMessage(reason, fallback); return current })
}
async function refresh(): Promise<void> {
  if (disposed) return
  const seq = ++refreshSeq
  loading.value = true
  try {
    const [list, runPage, areaList, tagList, jobList, channelList] = await Promise.all([
      reportCenterApi.templates(), reportCenterApi.runs(selected.value?.id),
      loadCatalog(areaApi.list(), areasError, tr('reportCenterView.areasLoadFailed'), areas.value, seq),
      loadCatalog(tagApi.list(), tagsError, tr('reportCenterView.tagsLoadFailed'), tags.value, seq),
      loadCatalog(calcJobApi.list(), jobsError, tr('reportCenterView.jobsLoadFailed'), jobs.value, seq),
      canConfigure.value
        ? loadCatalog(notificationApi.channels(), channelsError, tr('reportCenterView.channelsLoadFailed'), channels.value, seq)
        : Promise.resolve(channels.value).then(list => { if (!disposed && seq === refreshSeq) channelsError.value = ''; return list })
    ])
    if (disposed || seq !== refreshSeq) return
    templates.value = list; runs.value = runPage.items; areas.value = areaList; tags.value = tagList.filter(t => t.dataType !== 'String'); jobs.value = jobList; channels.value = channelList; readError.value = ''
    const older = continueFrom(runPage, 200); runsMore.value = older.more; runsNext.value = older.next
  } catch (e) { if (!disposed && seq === refreshSeq) readError.value = errorMessage(e, tr('reportCenterView.failedReadReport')) }
  finally { if (!disposed && seq === refreshSeq) loading.value = false }
}
async function loadOlderRuns(): Promise<void> {
  if (runsLoadingOlder.value || runsNext.value == null) return
  runsLoadingOlder.value = true
  try {
    const page = await reportCenterApi.runs(selected.value?.id, runsNext.value)
    const ids = new Set(runs.value.map(row => row.id))
    runs.value = [...runs.value, ...page.items.filter(row => !ids.has(row.id))]
    const older = continueFrom(page, 200)
    runsMore.value = older.more; runsNext.value = older.next; readError.value = ''
  } catch (e) { readError.value = errorMessage(e, tr('designReview2.loadOlderFailed')) }
  finally { runsLoadingOlder.value = false }
}
async function selectTemplate(t: ReportTemplate | null): Promise<void> {
  centerTab.value = 'archives'
  if (selected.value?.id !== t?.id) runs.value = []
  selected.value = t; await refresh()
}
async function filterArchives(value: unknown): Promise<void> {
  if (value === undefined || value === null || value === '') { await selectTemplate(null); return }
  const template = templates.value.find(item => item.id === value)
  if (!template) { actionError.value = tr('ux.reports.templateUnavailable'); return }
  await selectTemplate(template)
}
function addColumn(): void { const n = form.columns.length + 1; form.columns.push({ key: `c${n}`, title: tr('reportCenterView.column2', [n]), kind: 'TagAvg', tagId: tags.value[0]?.id ?? null, decimals: 2, unit: '' }) }
function openBatchColumns(): void {
  batchColumnForm.tagIds = []
  batchColumnForm.kinds = ['TagAvg', 'TagMax', 'TagMin']
  batchColumnForm.decimals = 2
  batchColumnsVisible.value = true
}
function addBatchColumns(): void {
  if (!canAddBatchColumns.value) return
  const selected = tags.value.filter(tag => batchColumnForm.tagIds.includes(tag.id))
  let added = 0, skipped = 0, n = form.columns.length + 1
  for (const tag of selected) {
    for (const kind of batchColumnForm.kinds) {
      if (form.columns.some(column => column.kind === kind && column.tagId === tag.id)) { skipped++; continue }
      while (form.columns.some(column => column.key === `c${n}`)) n++
      form.columns.push({ key: `c${n++}`, title: `${tag.name} ${kindLabels[kind]}`, kind, tagId: tag.id, decimals: batchColumnForm.decimals, unit: tag.unit ?? '' })
      added++
    }
  }
  batchColumnsVisible.value = false
  if (added) ElMessage.success(tr('reportCenterView.addedColumns', [added, skipped ? tr('reportCenterView.skippedDuplicateColumns', [skipped]) : '']))
  else ElMessage.info(tr('reportCenterView.noColumnsAddedSelectedTags'))
}
function duplicate(t: ReportTemplate): void {
  if (!canEditArea(t.areaId) || saving.value) return
  editing.value = null
  Object.assign(form, {
    ...empty(),
    ...t,
    name: tr('reportCenterView.copy', [t.name]).slice(0, 80),
    revision: 0,
    columns: t.columns.map(c => ({ ...c }))
  })
  mutationError.value = ''; editor.value = true
}
function open(t: ReportTemplate | null): void {
  const areaId = configurableAreas.value[0]?.id
  if (!t && areaId == null) return
  editing.value = t?.id ?? null
  const rememberedArea = readLastNumber('report-area')
  const rememberedChannel = readLastNumber('report-channel')
  const defaults = {
    ...empty(),
    areaId: rememberedArea != null && configurableAreas.value.some(area => area.id === rememberedArea) ? rememberedArea : areaId!,
    emailChannelId: rememberedChannel != null && emailChannels.value.some(channel => channel.id === rememberedChannel) ? rememberedChannel : null,
    emailRecipients: readLastText('report-recipients')
  }
  Object.assign(form, t ? { ...empty(), ...t, columns: t.columns.map(c => ({ ...c })) } : defaults)
  mutationError.value = ''; editor.value = true
}
async function save(): Promise<void> {
  if (!configurableAreas.value.some(a => a.id === form.areaId)) { mutationError.value = tr('reportCenterView.areaRequired'); return }
  saving.value = true; mutationError.value = ''
  try {
    await reportCenterApi.save(editing.value, { ...form })
    rememberNumber('report-area', form.areaId)
    rememberNumber('report-channel', form.emailChannelId)
    rememberText('report-recipients', form.emailRecipients)
    editor.value = false; ElMessage.success(tr('reportCenterView.saved')); await refresh()
  }
  catch (e) { mutationError.value = errorMessage(e, tr('reportCenterView.saveFailed')) }
  finally { saving.value = false }
}
async function remove(t: ReportTemplate): Promise<void> {
  try { await ElMessageBox.confirm(tr('reportCenterView.deleteTemplateArchivedReportsKept', [t.name]), tr('reportCenterView.confirmDelete'), { type: 'warning' }) } catch { return }
  actionError.value = ''
  try { await reportCenterApi.remove(t); actionError.value = ''; ElMessage.success(tr('reportCenterView.deleted')); await refresh() }
  catch (e) { actionError.value = errorMessage(e, tr('reportCenterView.deleteFailed')) }
}
// 每次生成都会留下一份不能删除的正式版本，进行中不允许再点
const generating = ref<number | null>(null)
async function generate(t: ReportTemplate): Promise<void> {
  if (generating.value !== null) return
  const existing = runs.value.filter(r => r.templateId === t.id).length
  try {
    await ElMessageBox.confirm(tr('reportCenterView.generateReportPreviousFullPeriod', [t.name, existing ? tr('reportCenterView.templateHasArchives', [existing]) : '']), tr('reportCenterView.confirmGeneration'), { type: 'warning', confirmButtonText: tr('reportCenterView.generate') })
  } catch { return }
  if (generating.value !== null) return
  generating.value = t.id
  actionError.value = ''
  try { const run = await reportCenterApi.generate(t.id); actionError.value = ''; ElMessage.success(tr('reportCenterView.generatedV', [run.periodKey, run.version])); await selectTemplate(t) }
  catch (e) { actionError.value = errorMessage(e, tr('reportCenterView.generationFailed')) }
  finally { generating.value = null }
}
async function preview(run: ReportRun): Promise<void> {
  if (disposed) return
  const seq = ++previewSeq
  table.value = null; previewError.value = ''; previewLoading.value = true; viewer.value = true
  try {
    const result = await reportCenterApi.run(run.id)
    if (disposed || seq !== previewSeq) return
    table.value = result.table
  } catch (e) {
    if (!disposed && seq === previewSeq) previewError.value = errorMessage(e, tr('reportCenterView.failedReadReport'))
  } finally { if (!disposed && seq === previewSeq) previewLoading.value = false }
}
async function download(run: ReportRun, format: 'xlsx' | 'pdf'): Promise<void> {
  actionError.value = ''
  try {
    const blob = await reportCenterApi.download(run.id, format)
    const a = document.createElement('a'); a.href = URL.createObjectURL(blob); a.download = `${run.templateName}_${run.periodKey}_v${run.version}.${format}`; a.click(); URL.revokeObjectURL(a.href)
  } catch (e) { actionError.value = await errorText(e, tr('reportCenterView.downloadFailedFileMissingChecksum')) }
}
async function openVerify(run: ReportRun): Promise<void> {
  if (disposed || signing.value) return
  const seq = ++verifySeq
  uploadSeq++; fileChecking.value = false
  verification.value = null; verifyCoverage.value = null; coverageError.value = ''; verifyLoading.value = true; verifier.value = true
  verifyRun.value = run; uploadResult.value = null; signError.value = ''; verifyError.value = ''; fileError.value = ''; Object.assign(signForm, { decision: 'approved', reason: '', password: '' })
  try {
    const [result, data] = await Promise.all([
      reportCenterApi.verify(run.id),
      reportCenterApi.run(run.id).then(value => value.table).catch((reason) => {
        if (!disposed && seq === verifySeq) coverageError.value = errorMessage(reason, tr('reportCenterView.coverageUnavailable'))
        return null
      })
    ])
    if (!disposed && seq === verifySeq) {
      verification.value = result
      verifyCoverage.value = data?.coverage ?? null
    }
  } catch (e) { if (!disposed && seq === verifySeq) verifyError.value = errorMessage(e, tr('reportCenterView.verificationFailed')) }
  finally { if (!disposed && seq === verifySeq) verifyLoading.value = false }
}
async function downloadSignature(format: 'xlsx' | 'pdf'): Promise<void> {
  const run = verifyRun.value; if (!run) return
  const seq = verifySeq
  fileError.value = ''
  try {
    const blob = await reportCenterApi.signature(run.id, format)
    if (disposed || seq !== verifySeq) return
    const a = document.createElement('a'); a.href = URL.createObjectURL(blob); a.download = `${run.templateName}_${run.periodKey}_v${run.version}.${format}.p7s`; a.click(); URL.revokeObjectURL(a.href)
  } catch (e) {
    const message = await errorText(e, tr('reportCenterView.signatureDownloadFailed'))
    if (!disposed && seq === verifySeq) fileError.value = message
  }
}
async function verifyUpload(event: Event): Promise<void> {
  const input = event.target as HTMLInputElement, file = input.files?.[0], run = verifyRun.value
  if (!file || !run || disposed || !verifier.value || signing.value) return
  const session = verifySeq, seq = ++uploadSeq
  const current = () => !disposed && session === verifySeq && seq === uploadSeq
  fileError.value = ''; uploadResult.value = null; fileChecking.value = true
  try {
    const result = await reportCenterApi.verifyFile(run.id, file)
    if (current()) uploadResult.value = result
  } catch (e) {
    if (current()) { fileError.value = errorMessage(e, tr('reportCenterView.verificationFailed2')); input.value = '' }
  } finally { if (current()) fileChecking.value = false }
}
async function submitSign(): Promise<void> {
  const run = verifyRun.value, step = nextStep.value
  if (!run || !step || disposed || signing.value || !verifier.value || verifyLoading.value || verification.value?.runId !== run.id) return
  const seq = verifySeq, payload = { step, ...signForm }
  signing.value = true; signError.value = ''
  try {
    await reportCenterApi.sign(run.id, payload)
    if (disposed || seq !== verifySeq) return
    ElMessage.success(tr('reportCenterView.signed3')); signForm.password = ''; signForm.reason = ''
    verification.value = null; verifyLoading.value = true
    try {
      const result = await reportCenterApi.verify(run.id)
      if (!disposed && seq === verifySeq) verification.value = result
    } catch (e) { if (!disposed && seq === verifySeq) verifyError.value = errorMessage(e, tr('reportCenterView.verificationFailed')) }
    finally { if (!disposed && seq === verifySeq) verifyLoading.value = false }
    if (!disposed && seq === verifySeq) await refresh()
  } catch (e) { if (!disposed && seq === verifySeq) { signError.value = errorMessage(e, tr('reportCenterView.signingFailed')); signForm.password = '' } }
  finally { signing.value = false }
}
watch(viewer, (visible) => { if (!visible) { previewSeq++; previewLoading.value = false; table.value = null } }, { flush: 'sync' })
watch(verifier, (visible) => { if (!visible) { verifySeq++; uploadSeq++; verifyLoading.value = false; fileChecking.value = false; verification.value = null; signForm.password = '' } }, { flush: 'sync' })
onMounted(refresh)
onBeforeUnmount(() => { disposed = true; previewSeq++; verifySeq++; uploadSeq++; refreshSeq++; signForm.password = '' })
</script>
<style scoped>
.col-row { display: flex; flex-wrap: wrap; gap: 6px; align-items: center; margin-bottom: 6px; }
.mono { font-family: ui-monospace, Consolas, monospace; }
.info-icon { color: var(--scada-text-muted); cursor: help; }
:deep(.report-summary-row) td { font-weight: 600; }
</style>
