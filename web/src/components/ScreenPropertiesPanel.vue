<template>
  <div class="properties-panel">
    <div class="section-title">
      <div class="property-heading-text">
        {{ selectedNodes.length > 1 ? $t('screenDesignerView.elementsSelected', [selectedNodes.length]) : selected ? $t('screenDesignerView.elementProperties') : $t('screenDesignerView.canvasProperties') }}
        <small v-if="selectedNodes.length === 1 && selected">{{ typeLabel(selected) }}<template v-if="selected.text && selected.type !== 'component' && selected.text !== typeLabel(selected)"> · {{ selected.text }}</template> · #{{ selected.id.slice(0, 6) }}</small>
        <small v-if="selectedNodes.length > 1 && selectedChangedCount" data-test="selection-dirty">{{ $t('screenDesignerView.dirtyCount', [selectedChangedCount]) }}</small>
        <small v-else-if="selectedNodes.length === 1 && selectedNodeChanged" data-test="node-dirty">{{ $t('screenDesignerView.unsaved') }}</small>
        <small v-if="tagValuesError" class="tag-values-error" data-test="designer-live-unavailable">{{ $t('screenDesignerView.liveUnavailable') }}</small>
        <small v-if="recipeCatalogError" class="tag-values-error" data-test="designer-recipe-catalog-error">{{ recipeCatalogError }}</small>
        <small v-if="recipeTemplateCatalogError" class="tag-values-error" data-test="designer-recipe-template-catalog-error">{{ recipeTemplateCatalogError }}</small>
        <small v-if="sequenceCatalogError" class="tag-values-error" data-test="designer-sequence-catalog-error">{{ sequenceCatalogError }}</small>
        <small v-if="scriptCatalogError" class="tag-values-error" data-test="designer-script-catalog-error">{{ scriptCatalogError }}</small>
      </div>
      <el-button class="mobile-panel-close" :icon="Close" circle size="small" :aria-label="$t('screenDesignerView.closePanel')" data-test="close-property-panel" @click="closePanel" />
    </div>
    <el-alert v-if="selectedNodes.length === 1 && selected?.locked" :title="$t('designerEfficiency.lockedReadonly')" type="warning" :closable="false" show-icon data-test="locked-readonly-hint" />
    <p v-else-if="selectedNodes.length > 1 && lockedSelectedCount" class="muted tiny" data-test="locked-skipped-hint">{{ $t('designerEfficiency.lockedSkippedHint', [lockedSelectedCount]) }}</p>
    <el-form label-position="top" size="small" :disabled="formDisabled">
      <details class="prop-group" open data-test="canvas-settings">
        <summary>{{ $t('screenDesignerView.canvasProperties') }}</summary>
        <el-form-item :label="$t('screenDesignerView.canvasWidth')"><el-input-number v-model="document.width" :min="320" :max="7680" :step="20" @change="resizeCanvas" /></el-form-item>
        <el-form-item :label="$t('screenDesignerView.canvasHeight')"><el-input-number v-model="document.height" :min="200" :max="4320" :step="20" @change="resizeCanvas" /></el-form-item>
        <el-form-item :label="$t('screenDesignerView.backgroundColor')"><ColorField v-model="document.background" :aria-label="$t('screenDesignerView.backgroundColor')" @change="commitField('background')" /></el-form-item>
        <el-form-item :label="$t('screenImageUx.allowExternal')">
          <el-switch :model-value="document.allowExternalImages === true" data-test="canvas-allow-external-images" @update:model-value="setAllowExternalImages" />
          <p class="field-hint">{{ $t('screenImageUx.allowExternalHint') }}</p>
        </el-form-item>
        <el-divider>{{ $t('screenDesignerView.styleClasses') }}</el-divider>
        <div v-for="(style, name) in document.styleClasses ?? {}" :key="name" class="hmi-command-row" data-test="style-class-row">
          <el-input :model-value="name" disabled style="width: 120px" />
          <ColorField compact :model-value="style.color ?? '#7394b8'" :aria-label="$t('screenDesignerView.defaultColor')" @update:model-value="(v: string) => setStyleClassValue(name, 'color', v)" />
          <el-input-number :model-value="style.fontSize ?? undefined" :min="8" :max="96" :controls="false" style="width: 80px" :aria-label="$t('screenDesignerView.fontSize')" @update:model-value="(v: number | undefined) => setStyleClassValue(name, 'fontSize', v)" />
          <el-button link type="danger" @click="removeStyleClass(name)">{{ $t('screenDesignerView.deleteStyleClass') }}</el-button>
        </div>
        <el-button size="small" data-test="style-class-add" @click="addStyleClass">{{ $t('screenDesignerView.addStyleClass') }}</el-button>
        <el-divider>{{ $t('screenDesignerView.screenVariables') }}</el-divider>
        <p class="field-hint">{{ $t('screenDesignerView.screenVariablesHint') }}</p>
        <div v-for="(value, name) in document.variables ?? {}" :key="name" class="hmi-command-row" data-test="screen-variable-row">
          <el-input :model-value="String(name)" disabled style="width: 120px" />
          <el-input :model-value="value" :aria-label="$t('screenDesignerView.variableValue')" style="flex: 1" data-test="screen-variable-value" @change="(v: string) => setVariableValue(String(name), v)" />
          <el-button link type="danger" :aria-label="$t('screenDesignerView.deleteVariable')" @click="removeVariable(String(name))">{{ $t('screenDesignerView.deleteVariable') }}</el-button>
        </div>
        <div class="hmi-command-row">
          <el-input v-model="newVariableName" :placeholder="$t('screenDesignerView.variableName')" :aria-label="$t('screenDesignerView.variableName')" style="width: 120px" data-test="screen-variable-name" />
          <el-input v-model="newVariableValue" :placeholder="$t('screenDesignerView.variableValue')" :aria-label="$t('screenDesignerView.variableValue')" style="flex: 1" data-test="screen-variable-new-value" />
          <el-button size="small" data-test="screen-variable-add" @click="addVariable">{{ $t('screenDesignerView.addVariable') }}</el-button>
        </div>
        <p v-if="variableError" class="field-hint" data-test="screen-variable-error">{{ variableError }}</p>
      </details>
      <template v-if="selectedNodes.length > 1">
        <p class="muted tiny">{{ $t('screenDesignerView.multiHint') }}</p>
        <el-divider>{{ $t('screenDesignerView.sharedProperties') }}</el-divider>
        <div class="field-pair">
          <el-form-item>
            <template #label>{{ $t('screenDesignerView.defaultColor') }}<span v-if="mixedOf('color')" class="mixed-value"> · {{ $t('screenDesignerView.mixedValue') }}</span></template>
            <ColorField compact :model-value="commonOf('color') ?? '#7394b8'" :aria-label="$t('screenDesignerView.defaultColor')" @update:model-value="(v: string) => applyAll('color', v)" />
          </el-form-item>
          <el-form-item>
            <template #label>{{ $t('screenDesignerView.activeColor') }}<span v-if="mixedOf('activeColor')" class="mixed-value"> · {{ $t('screenDesignerView.mixedValue') }}</span></template>
            <ColorField compact :model-value="commonOf('activeColor') ?? '#34d399'" :aria-label="$t('screenDesignerView.activeColor')" @update:model-value="(v: string) => applyAll('activeColor', v)" />
          </el-form-item>
        </div>
        <el-form-item :label="$t('screenDesignerView.rotation')">
          <el-input-number :model-value="commonOf('rotation')" :min="-360" :max="360" :placeholder="mixedOf('rotation') ? $t('screenDesignerView.mixedValue') : ''" @change="applyNumber('rotation', $event)" />
        </el-form-item>
        <el-form-item>
          <template #label>{{ $t('screenDesignerView.text') }}<span v-if="mixedOf('text')" class="mixed-value"> · {{ $t('screenDesignerView.mixedValue') }}</span></template>
          <el-input :model-value="commonOf('text')" maxlength="500" data-test="batch-text" :placeholder="mixedOf('text') ? $t('screenDesignerView.mixedValue') : ''" @change="applyAll('text', String($event))" />
        </el-form-item>
        <div class="field-pair">
          <el-form-item>
            <template #label>{{ $t('screenDesignerView.width') }}<span v-if="mixedOf('width')" class="mixed-value"> · {{ $t('screenDesignerView.mixedValue') }}</span></template>
            <el-input-number :model-value="commonOf('width')" :min="16" :max="document.width" :controls="false" data-test="batch-width" :placeholder="mixedOf('width') ? $t('screenDesignerView.mixedValue') : ''" @change="(v: number | undefined) => applyNumber('width', v)" />
          </el-form-item>
          <el-form-item>
            <template #label>{{ $t('screenDesignerView.high') }}<span v-if="mixedOf('height')" class="mixed-value"> · {{ $t('screenDesignerView.mixedValue') }}</span></template>
            <el-input-number :model-value="commonOf('height')" :min="16" :max="document.height" :controls="false" data-test="batch-height" :placeholder="mixedOf('height') ? $t('screenDesignerView.mixedValue') : ''" @change="(v: number | undefined) => applyNumber('height', v)" />
          </el-form-item>
        </div>
        <el-form-item :label="$t('screenDesignerView.textAlign')">
          <el-radio-group :model-value="commonOf('align') ?? ''" size="small" data-test="batch-align" @update:model-value="(v: string | number | boolean | undefined) => applyAll('align', v === 'left' || v === 'right' ? v : null)">
            <el-radio-button value="left">{{ $t('screenDesignerView.alignLeft') }}</el-radio-button>
            <el-radio-button value="center">{{ $t('screenDesignerView.alignCenter') }}</el-radio-button>
            <el-radio-button value="right">{{ $t('screenDesignerView.alignRight') }}</el-radio-button>
          </el-radio-group>
        </el-form-item>
        <div class="style-flags">
          <el-checkbox :model-value="!!commonOf('bold')" data-test="batch-bold" @update:model-value="(v: string | number | boolean) => applyAll('bold', v ? true : null)">{{ $t('screenDesignerView.textBold') }}</el-checkbox>
          <el-checkbox :model-value="!!commonOf('wrap')" data-test="batch-wrap" @update:model-value="(v: string | number | boolean) => applyAll('wrap', v ? true : null)">{{ $t('screenDesignerView.textWrap') }}</el-checkbox>
          <el-checkbox :model-value="!!commonOf('autoFit')" data-test="batch-autofit" @update:model-value="(v: string | number | boolean) => applyAll('autoFit', v ? true : null)">{{ $t('screenDesignerView.textAutoFit') }}</el-checkbox>
        </div>
        <div class="field-pair">
          <el-form-item>
            <template #label>{{ $t('screenDesignerView.shapeBorder') }}<span v-if="mixedOf('borderWidth')" class="mixed-value"> · {{ $t('screenDesignerView.mixedValue') }}</span></template>
            <el-input-number :model-value="commonOf('borderWidth') ?? undefined" :min="0" :max="10" data-test="batch-border" :placeholder="mixedOf('borderWidth') ? $t('screenDesignerView.mixedValue') : ''" @change="(v: number | undefined) => applyNumber('borderWidth', v)" />
          </el-form-item>
          <el-form-item>
            <template #label>{{ $t('screenDesignerView.shapeRadius') }}<span v-if="mixedOf('radius')" class="mixed-value"> · {{ $t('screenDesignerView.mixedValue') }}</span></template>
            <el-input-number :model-value="commonOf('radius') ?? undefined" :min="0" :max="200" data-test="batch-radius" :placeholder="mixedOf('radius') ? $t('screenDesignerView.mixedValue') : ''" @change="(v: number | undefined) => applyNumber('radius', v)" />
          </el-form-item>
        </div>
        <el-form-item v-if="batchShowFontSize">
          <template #label>{{ $t('screenDesignerView.fontSize') }}<span v-if="mixedOf('fontSize')" class="mixed-value"> · {{ $t('screenDesignerView.mixedValue') }}</span></template>
          <el-input-number :model-value="commonOf('fontSize') ?? undefined" :min="8" :max="96" :step="1" :placeholder="mixedOf('fontSize') ? $t('screenDesignerView.mixedValue') : ''" @change="(v: number | undefined) => applyAll('fontSize', v ?? null)" />
        </el-form-item>
        <div class="field-pair">
          <el-form-item>
            <template #label>{{ $t('screenDesignerView.unit') }}<span v-if="mixedOf('unit')" class="mixed-value"> · {{ $t('screenDesignerView.mixedValue') }}</span></template>
            <el-input :model-value="commonOf('unit')" maxlength="32" :placeholder="mixedOf('unit') ? $t('screenDesignerView.mixedValue') : ''" @change="applyAll('unit', $event)" />
          </el-form-item>
          <el-form-item>
            <template #label>{{ $t('screenDesignerView.decimals') }}<span v-if="mixedOf('decimals')" class="mixed-value"> · {{ $t('screenDesignerView.mixedValue') }}</span></template>
            <el-input-number :model-value="commonOf('decimals')" :min="0" :max="6" :placeholder="mixedOf('decimals') ? $t('screenDesignerView.mixedValue') : ''" @change="applyNumber('decimals', $event)" />
          </el-form-item>
        </div>
        <el-divider>{{ $t('screenDesignerView.multiBindTitle') }}</el-divider>
        <el-form-item :label="$t('screenDesignerView.alarmStateTag')">
          <TagSelect
            :model-value="commonOf('alarmTagId')" :tags="tags" :devices="devices" :values="tagValues"
            :remote="!embedded && tags.length > 400" :label-formatter="tagLabel"
            :aria-label="$t('screenDesignerView.alarmStateTag')"
            :placeholder="mixedOf('alarmTagId') ? $t('screenDesignerView.mixedValue') : ''"
            @update:model-value="(v: number | null | undefined) => applyAll('alarmTagId', v ?? null)" />
        </el-form-item>
        <el-form-item :label="$t('screenDesignerView.inputTag')">
          <TagSelect
            :model-value="commonOf('tagId')" :tags="tags" :devices="devices" :values="tagValues"
            :remote="!embedded && tags.length > 400" :label-formatter="tagLabel" :aria-label="$t('screenDesignerView.inputTag')"
            :placeholder="mixedOf('tagId') ? $t('screenDesignerView.mixedValue') : ''"
            @update:model-value="(v: number | null | undefined) => applyAll('tagId', v ?? null)" />
        </el-form-item>
        <el-divider>{{ $t('screenDesignerView.clickAction') }}</el-divider>
        <p class="muted tiny">{{ $t('screenDesignerView.multiActionHint') }}</p>
        <el-form-item :label="$t('screenDesignerView.action')">
          <el-select :model-value="commonAction(action => action.type)" :placeholder="mixedAction(action => action.type) ? $t('screenDesignerView.mixedValue') : ''" @update:model-value="(v: ScreenAction['type']) => setBatchActionType(v)">
            <el-option :label="$t('screenDesignerView.noAction')" value="none" />
            <el-option :label="$t('screenDesignerView.navigateToScreen')" value="navigate" />
            <el-option :label="$t('screenDesignerView.popupScreen')" value="popup" />
            <el-option :label="$t('screenDesignerView.controlWrite')" value="command" />
            <el-option :label="$t('hmi.sequence')" value="sequence" />
            <el-option :label="$t('hmi.recipeAction')" value="recipe" />
            <el-option :label="$t('hmi.scriptAction')" value="script" />
          </el-select>
        </el-form-item>
        <el-form-item v-if="batchShowsTarget" :label="$t('screenDesignerView.targetScreen')">
          <el-select :model-value="commonAction(action => action.screenId)" filterable @update:model-value="(v: number | null) => applyAction({ screenId: v ?? null })">
            <el-option v-for="screen in screens" :key="screen.id" :value="screen.id" :label="$t('screenDesignerView.screenOptionLabel', [screen.name, screen.publishedRevision ? '' : $t('screenDesignerView.unpublished')])" />
          </el-select>
        </el-form-item>
        <el-form-item v-if="batchActionType === 'sequence'" :label="$t('hmi.sequence')">
          <el-select :model-value="commonAction(action => action.sequenceId)" filterable @update:model-value="(v: number | null) => applyAction({ type: 'sequence', sequenceId: v ?? null })">
            <el-option v-for="sequence in sequences" :key="sequence.id" :value="sequence.id" :label="sequence.name" />
          </el-select>
        </el-form-item>
        <el-form-item v-if="batchActionType === 'script'" :label="$t('hmi.scriptAction')">
          <el-select :model-value="commonAction(action => action.jobId)" filterable @update:model-value="(v: number | null) => applyAction({ type: 'script', jobId: v ?? null })">
            <el-option v-for="item in calcJobs" :key="item.job.id" :value="item.job.id" :label="item.job.name" />
          </el-select>
        </el-form-item>
        <el-form-item v-if="batchActionType === 'script'" :label="$t('hmi.scriptArgument')">
          <el-input-number :model-value="commonAction(action => action.value)" :controls="false" data-test="batch-action-script-value" @change="(v: number | undefined) => v !== undefined && applyAction({ value: v })" />
        </el-form-item>
        <el-form-item v-if="batchActionType === 'recipe'" :label="$t('hmi.recipe')">
          <el-select :model-value="commonAction(action => action.recipeId)" filterable @update:model-value="(v: number | null) => applyAction({ type: 'recipe', recipeId: v ?? null })">
            <el-option v-for="recipe in recipes" :key="recipe.id" :value="recipe.id" :label="`${recipe.name} · v${recipe.version}`" />
          </el-select>
        </el-form-item>
        <template v-if="batchShowsCommand">
          <el-form-item :label="$t('screenDesignerView.outputTag')">
            <TagSelect
              :model-value="commonAction(action => action.tagId)" :tags="tags" :devices="devices" :values="tagValues" writable
              :remote="!embedded && tags.length > 400" :label-formatter="tagLabel" :aria-label="$t('screenDesignerView.outputTag')"
              @update:model-value="(v: number | null | undefined) => applyAction({ type: 'command', tagId: v ?? null })" />
          </el-form-item>
          <el-form-item :label="$t('screenDesignerView.valueToWrite')">
            <el-input-number :model-value="commonAction(action => action.value)" :controls="false" @change="(v: number | undefined) => v !== undefined && applyAction({ value: v })" />
          </el-form-item>
        </template>
        <el-divider>{{ $t('screenDesignerView.arrange') }}</el-divider>
        <div class="align-grid">
          <el-button v-for="operation in arrangeOperations" :key="operation" size="small" :disabled="operation.startsWith('space-') && selectedIds.length < 3" :data-test="`panel-arrange-${operation}`" @click="arrange(operation)">{{ $t(`screenDesignerView.arrange_${operation}`) }}</el-button>
        </div>
      </template>
      <template v-else-if="selected">
        <div v-if="selectedIssues.length" class="node-issues" role="alert" data-test="node-issues">
          <p class="node-issues-title">{{ $t('screenDesignerView.nodeIssueSummary', [selectedIssues.length]) }}</p>
          <button v-for="(issue, index) in selectedIssues" :key="`${issue.field}-${index}`" type="button" class="node-issue" @click="focusField(issue.field)">{{ issue.message }}</button>
        </div>

        <details class="prop-group" open data-test="property-group-basic">
          <summary>{{ $t('screenDesignerView.groupBasic') }}<el-button class="group-reset" link size="small" :title="$t('screenDesignerView.resetAppearanceHelp')" data-test="property-reset-basic" @click.stop.prevent="resetAppearance">{{ $t('screenDesignerView.restoreDefaults') }}</el-button>
          </summary>
          <el-form-item v-if="selected.type !== 'image'" :label="$t(selected.type === 'component' ? 'hmiComponent.titleTemplate' : 'screenDesignerView.text')">
            <el-input v-model="selected.text" maxlength="500" :aria-label="$t('screenDesignerView.elementText')" :placeholder="selected.type === 'component' ? '{{i18n.name}}' : ''" data-test="node-text" />
            <p v-if="selected.type === 'component'" class="field-hint">{{ $t('hmiComponent.titleHint') }}</p>
          </el-form-item>
          <div class="field-pair"><el-form-item :label="$t('screenDesignerView.positionX')"><el-input-number v-model="selected.x" :min="0" :max="document.width - selected.width" :controls="false" @change="commit" /></el-form-item>
            <el-form-item :label="$t('screenDesignerView.positionY')"><el-input-number v-model="selected.y" :min="0" :max="document.height - selected.height" :controls="false" @change="commit" /></el-form-item></div>
          <div class="field-pair"><el-form-item :label="$t('screenDesignerView.width')"><el-input-number v-model="selected.width" :min="selectedMinWidth" :max="document.width - selected.x" :controls="false" @change="commit" /></el-form-item>
            <el-form-item :label="$t('screenDesignerView.high')"><el-input-number v-model="selected.height" :min="selectedMinHeight" :max="document.height - selected.y" :controls="false" @change="commit" /></el-form-item></div>
          <el-form-item v-if="showEnglishText">
            <template #label><FieldLabel :label="$t('screenDesignerView.englishText')" :help="$t('screenDesignerView.helpEnglish')" /></template>
            <el-input v-model="englishText" maxlength="500" :placeholder="$t('screenDesignerView.defaultsToChineseText')" data-test="node-text-en" @change="commit" />
          </el-form-item>
          <el-form-item v-if="selected.type === 'symbol'" :label="$t('screenDesignerView.symbol')"><el-select v-model="selected.symbol" filterable data-test="node-symbol" @change="commit">
            <el-option v-for="sym in builtinSymbols" :key="sym.key" :value="sym.key" :label="symbolName(sym)" />
            <el-option v-for="sym in userSymbols" :key="sym.key" :value="`user:${sym.key}`" :label="$t('screenDesignerView.user', [sym.name])" /></el-select></el-form-item>
          <el-form-item>
            <template #label><FieldLabel :label="$t('screenDesignerView.rotation')" :help="$t('screenDesignerView.helpRotation')" /></template>
            <el-input-number v-model="selected.rotation" :min="-360" :max="360" :step="1" :disabled="selected.type === 'polyline' && !!(selected.source || selected.target)" @change="commitField('rotation')" />
          </el-form-item>
          <el-form-item v-if="showFontSize" :error="fieldError('fontSize')" data-field="fontSize">
            <template #label><FieldLabel :label="$t('screenDesignerView.fontSize')" :help="$t('screenDesignerView.helpFontSize')" /></template>
            <el-input-number :model-value="selected.fontSize ?? undefined" :min="8" :max="96" :step="1" :placeholder="String(defaultFontSizes[selected.type] ?? 16)" @update:model-value="(v: number | undefined) => { if (selected) { selected.fontSize = v ?? null; commitField('fontSize') } }" />
          </el-form-item>
          <div v-if="selected.type !== 'component'" class="field-pair">
            <el-form-item :label="$t('screenDesignerView.defaultColor')"><ColorField v-model="selected.color" :aria-label="$t('screenDesignerView.defaultColor')" @change="commitField('color')" /></el-form-item>
            <el-form-item :label="$t('screenDesignerView.activeColor')"><ColorField v-model="selected.activeColor" :aria-label="$t('screenDesignerView.activeColor')" @change="commitField('activeColor')" /></el-form-item>
          </div>
        </details>
        <details class="prop-group" data-test="property-group-responsive">
          <summary>{{ $t('designerEfficiency.responsiveGroup') }}</summary>
          <div class="field-pair">
            <el-form-item :label="$t('designerEfficiency.anchorX')">
              <el-radio-group :model-value="selected.anchorX ?? 0" size="small" data-test="anchor-x" @update:model-value="(v: string | number | boolean) => { if (selected) { selected.anchorX = Number(v); commitField('anchorX') } }">
                <el-radio-button :value="0">0</el-radio-button>
                <el-radio-button :value="0.5">0.5</el-radio-button>
                <el-radio-button :value="1">1</el-radio-button>
              </el-radio-group>
            </el-form-item>
            <el-form-item :label="$t('designerEfficiency.anchorY')">
              <el-radio-group :model-value="selected.anchorY ?? 0" size="small" data-test="anchor-y" @update:model-value="(v: string | number | boolean) => { if (selected) { selected.anchorY = Number(v); commitField('anchorY') } }">
                <el-radio-button :value="0">0</el-radio-button>
                <el-radio-button :value="0.5">0.5</el-radio-button>
                <el-radio-button :value="1">1</el-radio-button>
              </el-radio-group>
            </el-form-item>
          </div>
          <el-form-item :label="$t('designerEfficiency.scaleRule')">
            <el-select
              :model-value="selected.scaleRule ?? ''"
              clearable
              data-test="scale-rule"
              :aria-label="$t('designerEfficiency.scaleRule')"
              @update:model-value="(v: string) => { if (selected) { selected.scaleRule = v === 'stretch' || v === 'proportional' || v === 'fixed' ? v : null; commitField('scaleRule') } }"
            >
              <el-option :label="$t('designerEfficiency.ruleDefault')" value="" />
              <el-option :label="$t('designerEfficiency.ruleStretch')" value="stretch" />
              <el-option :label="$t('designerEfficiency.ruleProportional')" value="proportional" />
              <el-option :label="$t('designerEfficiency.ruleFixed')" value="fixed" />
            </el-select>
            <p class="field-hint">{{ $t('designerEfficiency.anchorHint') }}</p>
          </el-form-item>
        </details>
        <details v-if="showStyleSection" class="prop-group" open data-test="property-group-style">
          <summary>{{ $t('screenDesignerView.groupStyle') }}</summary>
          <el-form-item v-if="showTextStyle" :label="$t('screenDesignerView.textAlign')" data-test="text-align">
            <el-radio-group :model-value="selected.align ?? 'center'" size="small" @update:model-value="setAlign">
              <el-radio-button value="left">{{ $t('screenDesignerView.alignLeft') }}</el-radio-button>
              <el-radio-button value="center">{{ $t('screenDesignerView.alignCenter') }}</el-radio-button>
              <el-radio-button value="right">{{ $t('screenDesignerView.alignRight') }}</el-radio-button>
            </el-radio-group>
          </el-form-item>
          <div v-if="showTextStyle" class="style-flags">
            <el-checkbox :model-value="!!selected.wrap" data-test="text-wrap" @update:model-value="(v: string | number | boolean) => setStyleFlag('wrap', v)">{{ $t('screenDesignerView.textWrap') }}</el-checkbox>
            <el-checkbox :model-value="!!selected.autoFit" data-test="text-autofit" @update:model-value="(v: string | number | boolean) => setStyleFlag('autoFit', v)">{{ $t('screenDesignerView.textAutoFit') }}</el-checkbox>
            <el-checkbox :model-value="!!selected.bold" data-test="text-bold" @update:model-value="(v: string | number | boolean) => setStyleFlag('bold', v)">{{ $t('screenDesignerView.textBold') }}</el-checkbox>
          </div>
          <el-form-item :label="$t('screenDesignerView.styleClass')">
            <el-select :model-value="selected.styleClass ?? ''" clearable data-test="style-class" @update:model-value="(v: string) => { if (selected) { selected.styleClass = v || null; commitField('styleClass') } }">
              <el-option v-for="(_, name) in document.styleClasses ?? {}" :key="name" :label="name" :value="name" />
            </el-select>
          </el-form-item>
          <el-form-item :label="$t('screenDesignerView.hideOn')">
            <el-checkbox-group :model-value="selected.hideOn ?? []" @update:model-value="(v: (string | number | boolean)[]) => { if (selected) { selected.hideOn = v.map(String); commitField('hideOn') } }">
              <el-checkbox value="desktop">{{ $t('screenDesignerView.hideOnDesktop') }}</el-checkbox>
              <el-checkbox value="tablet">{{ $t('screenDesignerView.hideOnTablet') }}</el-checkbox>
              <el-checkbox value="mobile">{{ $t('screenDesignerView.hideOnMobile') }}</el-checkbox>
            </el-checkbox-group>
          </el-form-item>
          <el-form-item v-if="showShapeStyle" :label="$t('screenDesignerView.shapeOpacity')" data-test="shape-opacity">
            <el-slider :model-value="selected.opacity ?? 1" :min="0" :max="1" :step="0.05" @update:model-value="(v: number) => setStyleNumber('opacity', v)" />
          </el-form-item>
          <div v-if="showShapeStyle" class="field-pair">
            <el-form-item :label="$t('screenDesignerView.shapeBorder')"><el-input-number :model-value="selected.borderWidth ?? 2" :min="0" :max="10" :step="1" @update:model-value="(v: number | undefined) => setStyleNumber('borderWidth', v)" /></el-form-item>
            <el-form-item v-if="selected.type !== 'ellipse'" :label="$t('screenDesignerView.shapeRadius')">
              <el-input-number
                :model-value="selected.radius ?? (selected.type === 'button' ? 8 : 2)" :min="0" :max="200" :step="1"
                @update:model-value="(v: number | undefined) => setStyleNumber('radius', v)" />
            </el-form-item>
          </div>
        </details>
        <details v-if="selected.type === 'component'" class="prop-group" open data-test="property-group-component">
          <summary>{{ $t('hmiComponent.propertiesGroup') }}</summary>
          <template v-if="selectedHmiPackage">
            <el-form-item :label="$t('hmiComponent.package')" data-field="component">
              <div class="hmi-component-summary" data-test="component-package-summary">
                <div class="hmi-component-summary-head">
                  <strong>{{ hmiComponentName(selectedHmiPackage.manifest, locale) }}</strong>
                  <el-tag size="small">{{ selectedHmiPackage.id }}</el-tag>
                  <el-tag size="small" :type="selectedHmiPackage.signatureVerified ? 'success' : 'warning'">
                    {{ selectedHmiPackage.signatureVerified ? $t('hmiComponent.signatureVerified') : $t('hmiComponent.signatureUnverified') }}
                  </el-tag>
                </div>
                <p class="field-hint">{{ hmiComponentDescription(selectedHmiPackage.manifest, locale) }}</p>
                <p class="field-hint mono">{{ $t('hmiComponent.sdkHostSummary', [selectedHmiPackage.manifest.sdkVersion, selectedHmiPackage.manifest.minimumHostVersion]) }}</p>
              </div>
            </el-form-item>
            <el-form-item :label="$t('hmiComponent.version')" :error="fieldError('componentVersion')" data-field="componentVersion">
              <el-select :model-value="selected.componentVersion ?? ''" :aria-label="$t('hmiComponent.version')" data-test="component-version" @update:model-value="setComponentVersion">
                <el-option :label="$t('hmiComponent.followActiveVersion', [selectedHmiActive?.version ?? selectedHmiPackage.version])" value="" />
                <el-option v-for="item in componentVersionOptions" :key="item.version" :value="item.version"
                  :label="item.active ? $t('hmiComponent.versionActive', [item.version]) : `v${item.version}`" />
              </el-select>
              <p class="field-hint">{{ $t('hmiComponent.versionHint') }}</p>
            </el-form-item>
            <el-form-item :label="$t('hmiComponent.theme')" data-field="componentTheme">
              <el-select :model-value="selected.componentTheme ?? ''" :aria-label="$t('hmiComponent.theme')" data-test="component-theme" @update:model-value="setComponentTheme">
                <el-option :label="$t('hmiComponent.themeFollowHost')" value="" />
                <el-option v-for="name in componentThemeOptions" :key="name" :label="componentThemeLabel(name)" :value="name" />
              </el-select>
            </el-form-item>
            <el-divider data-field="componentParams">{{ $t('hmiComponent.parameters') }}</el-divider>
            <template v-if="selectedHmiPackage.manifest.params.length">
              <el-form-item v-for="param in selectedHmiPackage.manifest.params" :key="param.key"
                :label="hmiParamLabel(selectedHmiPackage.manifest, param, locale)"
                :error="fieldError(`param-${param.key}`)" :data-field="`param-${param.key}`">
                <el-input v-if="param.type === 'string'" :model-value="componentParamText(param.key)" maxlength="500"
                  :aria-label="hmiParamLabel(selectedHmiPackage.manifest, param, locale)"
                  :data-test="`component-param-${param.key}`"
                  @update:model-value="(value: string) => setComponentParam(param.key, value)" />
                <el-input-number v-else-if="param.type === 'number'" :model-value="componentParamNumber(param.key)"
                  :min="param.min ?? undefined" :max="param.max ?? undefined" :controls="false"
                  :aria-label="hmiParamLabel(selectedHmiPackage.manifest, param, locale)"
                  :data-test="`component-param-${param.key}`"
                  @update:model-value="(value: number | undefined) => setComponentParam(param.key, value ?? param.min ?? 0)" />
                <el-switch v-else-if="param.type === 'boolean'" :model-value="componentParamBool(param.key)"
                  :aria-label="hmiParamLabel(selectedHmiPackage.manifest, param, locale)"
                  :data-test="`component-param-${param.key}`"
                  @update:model-value="(value: string | number | boolean) => setComponentParam(param.key, !!value)" />
                <ColorField v-else-if="param.type === 'color'" :model-value="componentParamColor(param.key)"
                  :aria-label="hmiParamLabel(selectedHmiPackage.manifest, param, locale)"
                  :data-test="`component-param-${param.key}`"
                  @update:model-value="(value: string) => setComponentParam(param.key, value)" />
                <el-select v-else-if="param.type === 'enum'" :model-value="componentParamText(param.key)"
                  :aria-label="hmiParamLabel(selectedHmiPackage.manifest, param, locale)"
                  :data-test="`component-param-${param.key}`"
                  @update:model-value="(value: string) => setComponentParam(param.key, value)">
                  <el-option v-for="option in param.options ?? []" :key="option" :label="option" :value="option" />
                </el-select>
                <p class="field-hint">{{ componentParamHint(param) }}</p>
              </el-form-item>
            </template>
            <p v-else class="muted tiny">{{ $t('hmiComponent.noParameters') }}</p>
            <el-divider data-field="componentBindings">{{ $t('hmiComponent.bindings') }}</el-divider>
            <template v-if="selectedHmiPackage.manifest.bindings.length">
              <el-form-item v-for="binding in selectedHmiPackage.manifest.bindings" :key="binding.key"
                :label="hmiBindingLabel(selectedHmiPackage.manifest, binding, locale)"
                :error="fieldError(`binding-${binding.key}`)" :data-field="`binding-${binding.key}`">
                <TagSelect :model-value="componentBindingTagId(binding.key)" :tags="tags" :devices="devices" :values="tagValues"
                  :remote="!embedded && tags.length > 400" :label-formatter="tagLabel"
                  :aria-label="hmiBindingLabel(selectedHmiPackage.manifest, binding, locale)"
                  :data-test="`component-binding-${binding.key}`"
                  @update:model-value="(value: number | null | undefined) => setComponentBinding(binding.key, value)" />
                <p v-if="tagLiveText(componentBindingTagId(binding.key))" class="tag-live-row"
                  :class="tagLiveClass(componentBindingTagId(binding.key))" :title="tagLiveTitle(componentBindingTagId(binding.key))">
                  {{ $t('screenDesignerView.currentValue') }} · {{ tagLiveText(componentBindingTagId(binding.key)) }}
                </p>
                <p class="field-hint">{{ componentBindingHint(binding) }}</p>
              </el-form-item>
            </template>
            <p v-else class="muted tiny">{{ $t('hmiComponent.noBindings') }}</p>
            <el-divider>{{ $t('hmiComponent.runtimeContract') }}</el-divider>
            <dl class="hmi-component-contract">
              <div><dt>{{ $t('hmiComponent.permissions') }}</dt><dd>{{ selectedHmiPackage.manifest.permissions.join(', ') }}</dd></div>
              <div><dt>{{ $t('hmiComponent.subscription') }}</dt><dd>{{ $t('hmiComponent.subscriptionSummary', [selectedHmiPackage.manifest.subscription.mode, selectedHmiPackage.manifest.subscription.throttleMs]) }}</dd></div>
              <div><dt>{{ $t('hmiComponent.lifecycle') }}</dt><dd>{{ $t('hmiComponent.lifecycleSummary', [selectedHmiPackage.manifest.lifecycle.mount, selectedHmiPackage.manifest.lifecycle.update, selectedHmiPackage.manifest.lifecycle.unmount]) }}</dd></div>
            </dl>
          </template>
          <el-alert v-else type="error" :closable="false" show-icon
            :title="selected.componentKey ? $t('hmiComponent.missing', [selected.componentKey, selected.componentVersion ?? '']) : $t('hmiComponent.missingKey')"
            data-test="component-package-missing" />
        </details>
        <details v-if="hasTypeSection" class="prop-group" open data-test="property-group-type">
          <summary>{{ $t('screenDesignerView.groupType') }}</summary>
        <template v-if="selected.type === 'template'">
          <el-divider data-field="bindings">{{ $t('screenDesignerView.templateBindings') }}</el-divider>
          <p class="muted tiny">{{ $t('screenDesignerView.templateBindingTitle', [selected.templateKey]) }}</p>
          <el-form-item :label="$t('screenDesignerView.templateVersion')" data-field="templateVersion">
            <el-select :model-value="selected.templateVersion ?? 0" :aria-label="$t('screenDesignerView.templateVersion')" data-test="template-version" @update:model-value="(v: number) => { if (selected) { selected.templateVersion = v > 0 ? v : null; commitField('templateVersion') } }">
              <el-option :label="$t('screenDesignerView.templateVersionLatest')" :value="0" />
              <el-option v-for="v in templateVersionOptions" :key="v" :label="`v${v}`" :value="v" />
            </el-select>
            <p class="field-hint">{{ $t('screenDesignerView.templateVersionHint') }}</p>
          </el-form-item>
          <el-form-item v-for="b in selected.bindings ?? []" :key="b.key" :label="b.key">
            <TagSelect v-model="b.tagId" :tags="tags" :devices="devices" :values="tagValues" :remote="!embedded && tags.length > 400" :label-formatter="tagLabel" :aria-label="b.key" :data-test="`binding-${b.key}`" @change="commit" />
            <p v-if="tagLiveText(b.tagId)" class="tag-live-row" :class="tagLiveClass(b.tagId)" :title="tagLiveTitle(b.tagId)">{{ $t('screenDesignerView.currentValue') }} · {{ tagLiveText(b.tagId) }}</p>
          </el-form-item>
          <template v-if="selectedTemplateTextParams.length">
            <el-divider>{{ $t('designerEfficiency.templateTextParams') }}</el-divider>
            <el-form-item v-for="key in selectedTemplateTextParams" :key="`param-${key}`" :label="key" data-field="bindings">
              <el-input :model-value="selected.params?.[key] ?? ''" :aria-label="key" :data-test="`template-param-${key}`" :placeholder="$t('designerEfficiency.paramPlaceholder')" @update:model-value="(v: string) => setTemplateParam(key, v)" />
            </el-form-item>
          </template>
          <div class="template-actions">
            <el-button size="small" @click="syncBindings(selected)">{{ $t('screenDesignerView.syncPlaceholders') }}</el-button>
            <el-button size="small" data-test="template-sync-instances" @click="syncAllInstances">{{ $t('designerEfficiency.syncInstances') }}</el-button>
          </div>
          <p v-if="fieldError('bindings')" class="field-error">{{ fieldError('bindings') }}</p>
        </template>
        <template v-else>
        <template v-if="selected.type === 'polyline'">
          <el-divider data-field="polyline">{{ $t('hmi.polyline') }}</el-divider>
          <div v-for="end in pipeEnds" :key="end">
            <el-form-item :label="$t(`hmi.${end}`)"><el-select :model-value="selected[end]?.nodeId" filterable clearable :aria-label="$t(`hmi.${end}`)" :data-test="`pipe-${end}`" @update:model-value="pipeEndUpdates[end]">
              <el-option v-for="node in document.nodes.filter(node => node.id !== selected?.id && !['polyline', 'template'].includes(node.type))" :key="node.id" :value="node.id" :label="node.text || node.id" /></el-select></el-form-item>
            <el-form-item v-if="selected[end]" :label="$t('hmi.port')">
              <el-select :model-value="selected[end]?.port" :aria-label="`${$t(`hmi.${end}`)} ${$t('hmi.port')}`" @update:model-value="pipePortUpdates[end]">
                <el-option v-for="port in pipePorts" :key="port" :value="port" :label="$t(`hmi.${port}`)" />
              </el-select>
            </el-form-item>
          </div>
          <template v-if="!selected.source && !selected.target">
            <el-divider>{{ $t('hmi.points') }}</el-divider>
            <div v-for="(point, index) in selected.points" :key="index" class="hmi-config-row" data-test="pipe-point-row">
              <el-input-number v-model="point.x" :min="0" :max="100" :controls="false" :aria-label="`X ${index + 1}`" @change="commit" />
              <el-input-number v-model="point.y" :min="0" :max="100" :controls="false" :aria-label="`Y ${index + 1}`" @change="commit" />
              <el-tooltip :content="$t('hmi.remove')"><el-button :icon="Delete" :aria-label="$t('hmi.remove')" :disabled="(selected.points?.length ?? 0) <= 2" @click="selected.points?.splice(index, 1); commit()" /></el-tooltip>
            </div>
            <el-button :icon="Plus" :disabled="(selected.points?.length ?? 0) >= 64" data-test="pipe-add-point" @click="addPipePoint">{{ $t('hmi.addPoint') }}</el-button>
          </template>
          <p v-if="fieldError('polyline')" class="field-error">{{ fieldError('polyline') }}</p>
        </template>
        <template v-if="hasFeature(selected.type, 'states')">
          <el-divider data-field="states">{{ $t('hmi.states') }}</el-divider>
          <el-button v-if="!selected.states?.length && !hasFeature(selected.type, 'positional')" :icon="Plus" data-test="node-common-states" @click="addCommonStates">{{ $t('hmi.enableStates') }}</el-button>
          <div v-for="(item, index) in selected.states" :key="index" class="hmi-state-row" data-test="node-state-row">
            <el-input-number v-model="item.value" :controls="false" :step="1" :aria-label="$t('hmi.stateValue')" @change="commitField('state-value')" />
            <el-input v-model="item.label" maxlength="40" :aria-label="$t('hmi.stateLabel')" @change="commitField('state-label')" />
            <ColorField compact v-model="item.color" :aria-label="$t('hmi.stateColor')" @change="commitField('state-color')" />
            <el-tooltip :content="$t('hmi.remove')"><el-button :icon="Delete" :aria-label="$t('hmi.remove')" @click="selected.states?.splice(index, 1); commit()" /></el-tooltip>
          </div>
          <el-button v-if="selected.states?.length" :icon="Plus" :disabled="selected.states.length >= stateLimit" data-test="node-add-state" @click="addState">{{ $t('hmi.addState') }}</el-button>
          <p v-if="hasFeature(selected.type, 'positional')" class="field-hint">{{ $t('hmi.positionsHint') }}</p>
          <div v-if="selected.states?.length" class="state-preview" data-test="state-preview">
            <span v-for="state in selected.states" :key="state.value" class="state-chip"><i :style="{ backgroundColor: state.color }" />{{ state.label || state.value }}</span>
          </div>
          <p v-if="fieldError('states')" class="field-error">{{ fieldError('states') }}</p>
        </template>
        <template v-if="selected.type === 'reset' || selected.type === 'silence'">
          <el-divider :data-field="selected.type === 'reset' ? 'reset' : 'silence'">{{ selected.type === 'reset' ? $t('hmi.reset') : $t('hmi.silence') }}</el-divider>
          <template v-if="selected.type === 'reset'">
            <el-form-item :label="$t('hmi.resetMode')" :error="fieldError('reset')">
              <el-select v-model="selected.resetMode" :aria-label="$t('hmi.resetMode')" data-test="node-reset-mode" @change="commitField('reset')">
                <el-option :label="$t('hmi.resetModeAlarms')" value="alarms" />
                <el-option :label="$t('hmi.resetModeTag')" value="tag" />
              </el-select>
            </el-form-item>
            <template v-if="selected.resetMode === 'tag'">
              <el-form-item :label="$t('screenDesignerView.controlTag')">
                <TagSelect v-model="selected.action.tagId" :tags="tags" :devices="devices" :values="tagValues" writable :remote="!embedded && tags.length > 400" :label-formatter="tagLabel" :aria-label="$t('screenDesignerView.controlTag')" data-test="node-reset-tag" @change="setResetTag" />
                <p v-if="tagLiveText(selected.action.tagId)" class="tag-live-row" :class="tagLiveClass(selected.action.tagId)" :title="tagLiveTitle(selected.action.tagId)">{{ $t('screenDesignerView.currentValue') }} · {{ tagLiveText(selected.action.tagId) }}</p>
              </el-form-item>
              <el-form-item :label="$t('screenDesignerView.valueToWrite')">
                <el-input-number v-model="selected.action.value" :controls="false" :step="1" @change="commitField('reset')" />
              </el-form-item>
            </template>
            <p class="field-hint">{{ $t('hmi.resetHint') }}</p>
          </template>
          <template v-else>
            <el-form-item :label="$t('hmi.silenceMinutes')" :error="fieldError('silence')">
              <el-input-number :model-value="selected.silenceMinutes ?? 5" :min="1" :max="120" :step="1" data-test="node-silence-minutes" @update:model-value="(v: number | undefined) => { if (selected) { selected.silenceMinutes = v ?? 5; commitField('silence') } }" />
            </el-form-item>
            <p class="field-hint">{{ $t('hmi.silenceHint') }}</p>
          </template>
        </template>
        <template v-if="selected.type === 'recipe'">
          <el-divider data-field="recipe">{{ $t('hmi.recipe') }}</el-divider>
          <el-form-item :label="$t('hmi.recipeTemplate')" :error="fieldError('recipe')" data-field="recipe">
            <el-select v-model="selected.recipeTemplateId" filterable clearable :placeholder="$t('hmi.recipePickTemplate')" data-test="node-recipe-template" @change="commitField('recipe')">
              <el-option v-for="template in recipeTemplates" :key="template.id" :value="template.id" :label="`${template.name}${template.dualApproval ? ` · ${$t('hmi.recipeDual')}` : ''}`" />
            </el-select>
            <p class="field-hint">{{ $t('hmi.recipeControlHint') }}</p>
          </el-form-item>
        </template>
        <template v-if="selected.type === 'equipment-panel'">
          <el-divider data-field="commands">{{ $t('hmi.commands') }}</el-divider>
          <div v-for="(command, index) in selected.commands" :key="command.key" class="hmi-command-row" data-test="panel-command-row">
            <el-form-item :label="$t('hmi.commandLabel')"><el-input v-model="command.label" maxlength="40" :aria-label="$t('hmi.commandLabel')" @change="commitField('command-label')" /></el-form-item>
            <el-form-item :label="$t('hmi.commandTag')">
              <TagSelect v-model="command.tagId" :tags="tags" :devices="devices" :values="tagValues" writable :remote="!embedded && tags.length > 400" :label-formatter="tagLabel" :aria-label="$t('hmi.commandTag')" @change="commit" />
              <p v-if="tagLiveText(command.tagId)" class="tag-live-row" :class="tagLiveClass(command.tagId)" :title="tagLiveTitle(command.tagId)">{{ $t('screenDesignerView.currentValue') }} · {{ tagLiveText(command.tagId) }}</p>
            </el-form-item>
            <div class="hmi-config-row">
              <el-input-number v-model="command.value" :controls="false" :step="1" :aria-label="$t('hmi.commandValue')" @change="commitField('command-value')" />
              <el-tooltip :content="$t('screenDesignerView.helpCommandValue')"><el-icon class="field-help" role="img" :aria-label="$t('screenDesignerView.helpCommandValue')"><QuestionFilled /></el-icon></el-tooltip>
              <el-tooltip :content="$t('hmi.remove')"><el-button :icon="Delete" :aria-label="$t('hmi.remove')" @click="selected.commands?.splice(index, 1); commit()" /></el-tooltip>
            </div>
          </div>
          <el-button :icon="Plus" :disabled="(selected.commands?.length ?? 0) >= 8" data-test="panel-add-command" @click="addPanelCommand">{{ $t('hmi.addCommand') }}</el-button>
          <p v-if="fieldError('commands')" class="field-error">{{ fieldError('commands') }}</p>
        </template>
        <el-form-item v-if="selected.type === 'image'" data-field="image">
          <template #label><FieldLabel :label="$t('screenDesignerView.imageURL')" :help="$t('screenDesignerView.helpImage')" /></template>
          <template v-if="isDataImage(selected.text)">
            <div class="image-preview" data-test="node-image-preview"><img :src="selected.text" alt="" /></div>
            <el-button size="small" data-test="node-image-remove" @click="clearImage">{{ $t('screenImageUx.remove') }}</el-button>
          </template>
          <el-input v-else v-model="selected.text" maxlength="500" data-test="node-image-url" @change="commit" />
          <div class="image-upload">
            <el-button size="small" :icon="Upload" :loading="imageUploading" data-test="node-image-upload" @click="imageInput?.click()">{{ $t('screenImageUx.upload') }}</el-button>
            <input ref="imageInput" class="hidden-file" type="file" accept="image/png,image/jpeg,image/webp,image/gif" data-test="node-image-file" @change="onImageFile" />
          </div>
          <p class="field-hint">{{ $t('screenImageUx.limits') }}</p>
          <p v-if="imageError" class="field-error" data-test="node-image-error">{{ imageError }}</p>
        </el-form-item>
        <el-form-item v-if="multiTagTypes.includes(selected.type)" :error="fieldError('charts')" data-field="charts">
          <template #label><FieldLabel :label="$t('screenDesignerView.dataTags')" :help="$t('screenDesignerView.helpChartTags')" /></template>
          <TagSelect v-model="selected.tags" :tags="tags" :devices="devices" :values="tagValues" multiple :remote="!embedded && tags.length > 400" :label-formatter="tagLabel" :aria-label="$t('screenDesignerView.dataTags')" data-test="node-chart-tags" @change="commit" />
        </el-form-item>
        <el-form-item v-if="hasFeature(selected.type, 'window')" :error="fieldError('window')" data-field="window">
          <template #label><FieldLabel :label="$t('screenDesignerView.windowSeconds')" :help="$t('screenDesignerView.helpWindow')" /></template>
          <el-input-number :model-value="selected.windowSec ?? 300" :min="10" :max="86400" :step="10" @update:model-value="(v: number | undefined) => { if (selected) { selected.windowSec = v ?? 300; commitField('window') } }" />
        </el-form-item>
        <template v-if="hasFeature(selected.type, 'gauge')">
          <el-divider data-field="gaugeBands">{{ $t('screenDesignerView.gaugeBands') }}</el-divider>
          <div v-for="(band, index) in selected.gaugeBands ?? []" :key="index" class="gauge-band-row" data-test="gauge-band-row">
            <el-input-number :model-value="band.from" :min="selected.min" :max="selected.max" :controls="false" :aria-label="$t('screenDesignerView.gaugeBandFrom')" @update:model-value="(v: number | undefined) => updateGaugeBand(index, 'from', v)" />
            <el-input-number :model-value="band.to" :min="selected.min" :max="selected.max" :controls="false" :aria-label="$t('screenDesignerView.gaugeBandTo')" @update:model-value="(v: number | undefined) => updateGaugeBand(index, 'to', v)" />
            <ColorField compact :model-value="band.color" :aria-label="$t('screenDesignerView.gaugeBandColor')" @update:model-value="(v: string) => updateGaugeBand(index, 'color', v)" />
            <el-tooltip :content="$t('hmi.remove')"><el-button :icon="Delete" :aria-label="$t('hmi.remove')" @click="removeGaugeBand(index)" /></el-tooltip>
          </div>
          <el-button :icon="Plus" :disabled="(selected.gaugeBands?.length ?? 0) >= 6" data-test="gauge-band-add" @click="addGaugeBand">{{ $t('screenDesignerView.gaugeBandAdd') }}</el-button>
          <el-form-item>
            <template #label>{{ $t('screenDesignerView.setpoint') }}</template>
            <div class="style-flags">
              <el-checkbox :model-value="selected.setpoint != null" data-test="gauge-setpoint-toggle" @update:model-value="toggleSetpoint">{{ $t('screenDesignerView.setpointShow') }}</el-checkbox>
              <el-input-number v-if="selected.setpoint != null" v-model="selected.setpoint" :min="selected.min" :max="selected.max" :controls="false" data-test="gauge-setpoint" @change="commitField('setpoint')" />
            </div>
          </el-form-item>
          <p class="field-hint">{{ $t('screenDesignerView.gaugeBandHint') }}</p>
          <p v-if="fieldError('gaugeBands') || fieldError('setpoint')" class="field-error">{{ fieldError('gaugeBands') || fieldError('setpoint') }}</p>
        </template>
        <template v-if="hasFeature(selected.type, 'table')">
          <el-divider data-field="tableColumns">{{ $t('screenDesignerView.tableColumns') }}</el-divider>
          <el-checkbox-group :model-value="selected.tableColumns ?? defaultTableColumns(selected)" data-test="table-columns" @update:model-value="setTableColumns">
            <el-checkbox v-for="choice in tableColumnChoices" :key="choice.key" :value="choice.key">{{ $t(choice.labelKey) }}</el-checkbox>
          </el-checkbox-group>
          <p class="field-hint">{{ $t('screenDesignerView.tableColumnsHint') }}</p>
          <p v-if="fieldError('tableColumns')" class="field-error">{{ fieldError('tableColumns') }}</p>
        </template>
        <template v-if="chartOptionTypes.includes(selected.type)">
          <el-divider data-field="chartOptions">{{ $t('screenDesignerView.chartOptions') }}</el-divider>
          <div class="style-flags">
            <el-checkbox :model-value="selected.chartOptions?.legend ?? true" data-test="chart-legend" @update:model-value="(v: unknown) => setChartOption('legend', !!v)">{{ $t('screenDesignerView.chartLegend') }}</el-checkbox>
            <el-checkbox :model-value="selected.chartOptions?.grid ?? true" data-test="chart-grid" @update:model-value="(v: unknown) => setChartOption('grid', !!v)">{{ $t('screenDesignerView.chartGrid') }}</el-checkbox>
            <el-checkbox :model-value="selected.chartOptions?.dataLabels ?? false" data-test="chart-labels" @update:model-value="(v: unknown) => setChartOption('dataLabels', !!v)">{{ $t('screenDesignerView.chartDataLabels') }}</el-checkbox>
          </div>
          <el-form-item>
            <template #label>{{ $t('screenDesignerView.chartYUnit') }}</template>
            <el-input :model-value="selected.chartOptions?.yUnit ?? ''" maxlength="32" data-test="chart-y-unit" @change="(v: string) => setChartOption('yUnit', v)" />
          </el-form-item>
          <template v-if="chartTargetTypes.includes(selected.type)">
            <el-divider>{{ $t('screenDesignerView.chartTargetLines') }}</el-divider>
            <div v-for="(line, index) in selected.chartOptions?.targetLines ?? []" :key="index" class="chart-target-row" data-test="chart-target-row">
              <el-input-number :model-value="line.value" :controls="false" :aria-label="$t('screenDesignerView.chartTargetValue')" @update:model-value="(v: number | undefined) => updateChartTarget(index, 'value', v)" />
              <ColorField compact :model-value="line.color" :aria-label="$t('screenDesignerView.chartTargetColor')" @update:model-value="(v: string) => updateChartTarget(index, 'color', v)" />
              <el-input :model-value="line.label ?? ''" maxlength="40" :aria-label="$t('screenDesignerView.chartTargetLabel')" @change="(v: string) => updateChartTarget(index, 'label', v)" />
              <el-tooltip :content="$t('hmi.remove')"><el-button :icon="Delete" :aria-label="$t('hmi.remove')" @click="removeChartTarget(index)" /></el-tooltip>
            </div>
            <el-button :icon="Plus" :disabled="(selected.chartOptions?.targetLines?.length ?? 0) >= 4" data-test="chart-target-add" @click="addChartTarget">{{ $t('screenDesignerView.chartTargetAdd') }}</el-button>
            <p class="field-hint">{{ $t('screenDesignerView.chartTargetHint') }}</p>
          </template>
          <p class="field-hint">{{ $t('screenDesignerView.chartOptionHint') }}</p>
          <p v-if="fieldError('chartOptions')" class="field-error">{{ fieldError('chartOptions') }}</p>
        </template>
        <template v-if="hasFeature(selected.type, 'animation')">
          <el-divider data-field="animation">{{ $t('screenDesignerView.animation') }}</el-divider>
          <el-form-item>
            <template #label><FieldLabel :label="$t('screenDesignerView.animationType')" :help="$t('screenDesignerView.helpAnimation')" /></template>
            <el-select :model-value="selected.animation?.type ?? 'none'" :aria-label="$t('screenDesignerView.animationType')" data-test="node-anim-type" @update:model-value="setAnimType">
              <el-option :label="$t('screenDesignerView.noAnimation')" value="none" />
              <el-option v-if="['symbol', 'pipe', 'polyline', 'pump', 'valve'].includes(selected.type)" :label="$t('screenDesignerView.rotate')" value="rotate" />
              <el-option v-if="['symbol', 'pipe', 'polyline', 'tank'].includes(selected.type)" :label="$t('screenDesignerView.level')" value="level" />
              <el-option v-if="['symbol', 'pipe', 'polyline'].includes(selected.type)" :label="$t('screenDesignerView.flow')" value="flow" />
            </el-select>
          </el-form-item>
          <el-form-item v-if="selected.animation" :label="$t('screenDesignerView.trigger')"><el-select :model-value="selected.animation.source" :aria-label="$t('screenDesignerView.trigger')" @update:model-value="(v: string) => setAnimField('source', v as ScreenAnimation['source'])">
            <el-option :label="$t('screenDesignerView.valueMapping')" value="value" />
            <el-option :label="$t('screenDesignerView.stateTrigger')" value="state" />
          </el-select></el-form-item>
          <el-form-item v-if="selected.animation?.source === 'value'" :label="$t('screenDesignerView.driverTag')">
            <TagSelect
              :model-value="selected.animation.tagId" :tags="tags" :devices="devices" :values="tagValues"
              :remote="!embedded && tags.length > 400" :label-formatter="tagLabel" :aria-label="$t('screenDesignerView.driverTag')"
              data-test="node-anim-tag" @update:model-value="(v: number | null | undefined) => setAnimField('tagId', v ?? null)" />
            <p v-if="tagLiveText(selected.animation.tagId)" class="tag-live-row" :class="tagLiveClass(selected.animation.tagId)" :title="tagLiveTitle(selected.animation.tagId)">{{ $t('screenDesignerView.currentValue') }} · {{ tagLiveText(selected.animation.tagId) }}</p>
          </el-form-item>
          <div v-if="selected.animation?.source === 'value'" class="field-pair">
            <el-form-item :label="$t('screenDesignerView.inputMin')">
              <el-input-number
                :model-value="selected.animation.from" :controls="false" :step="1"
                @update:model-value="(v: number | undefined) => setAnimField('from', v ?? 0)" />
            </el-form-item>
            <el-form-item :label="$t('screenDesignerView.inputMax')"><el-input-number :model-value="selected.animation.to" :controls="false" :step="1" @update:model-value="(v: number | undefined) => setAnimField('to', v ?? 100)" /></el-form-item></div>
          <div v-if="selected.animation && selected.animation.type !== 'flow'" class="field-pair">
            <el-form-item :label="$t('screenDesignerView.outputMin')">
              <el-input-number
                :model-value="selected.animation.outFrom" :controls="false" :step="1"
                @update:model-value="(v: number | undefined) => setAnimField('outFrom', v ?? 0)" />
            </el-form-item>
            <el-form-item :label="$t('screenDesignerView.outputMax')">
              <el-input-number :model-value="selected.animation.outTo" :controls="false" :step="1"
                @update:model-value="(v: number | undefined) => setAnimField('outTo', v ?? 360)" />
            </el-form-item></div>
          <p v-if="selected.animation" class="animation-summary" data-test="animation-preview">
            {{ animationSummary(selected.animation) }}<el-button class="group-reset" link size="small"
              :title="$t('screenDesignerView.resetAnimationHelp')" data-test="property-reset-animation"
              @click.stop.prevent="resetAnimation">{{ $t('screenDesignerView.restoreDefaults') }}</el-button>
          </p>
          <p v-if="fieldError('animation')" class="field-error">{{ fieldError('animation') }}</p>
        </template>
        <el-form-item v-if="selected.type === 'oee-kpi'" :error="fieldError('oee')" data-field="oee">
          <template #label><FieldLabel :label="$t('model.line')" :help="$t('screenDesignerView.helpOee')" /></template>
          <el-input-number :model-value="selected.lineId ?? undefined" :min="1" :step="1" @update:model-value="(v: number | undefined) => { if (selected) { selected.lineId = v ?? null; commitField('oee') } }" />
        </el-form-item>
        </template>
        </details>
        <details v-if="hasDataSection" class="prop-group" open data-test="property-group-data">
          <summary>{{ isControlSelected ? $t('screenDesignerView.controlConfig') : $t('screenDesignerView.groupData') }}<el-button
              class="group-reset" link size="small" :title="$t('screenDesignerView.resetDataHelp')"
              data-test="property-reset-data" @click.stop.prevent="resetData">{{ $t('screenDesignerView.restoreDefaults') }}</el-button>
          </summary>
          <template v-if="isControlSelected">
          <el-form-item :label="$t('screenDesignerView.controlTag')" :error="fieldError('control')" data-field="control">
            <TagSelect v-model="selected.action.tagId" :tags="tags" :devices="devices" :values="tagValues" writable :remote="!embedded && tags.length > 400" :label-formatter="tagLabel" :aria-label="$t('screenDesignerView.controlTag')" data-test="node-control-tag" @change="setControlTag" />
            <p v-if="tagLiveText(selected.action.tagId, selected.unit)" class="tag-live-row" :class="tagLiveClass(selected.action.tagId)" :title="tagLiveTitle(selected.action.tagId)">{{ $t('screenDesignerView.currentValue') }} · {{ tagLiveText(selected.action.tagId, selected.unit) }}</p>
            <p class="field-hint">{{ $t('screenDesignerView.controlTagHint') }}</p>
            <div v-if="selected.tagId !== selected.action.tagId" class="field-hint">
              {{ $t('screenDesignerView.controlTagMismatch') }}
              <el-button link type="primary" size="small" data-test="sync-control-tag" @click="syncControlTag">{{ $t('screenDesignerView.syncControlTag') }}</el-button>
            </div>
          </el-form-item>
          <template v-if="selected.type === 'jog' || selected.type === 'pulse'">
            <div class="field-pair" data-field="momentary">
              <el-form-item :label="$t('hmi.releaseValue')" :error="fieldError('momentary')">
                <el-input-number :model-value="selected.releaseValue ?? 0" :controls="false" :step="1" data-test="node-release-value" @update:model-value="(v: number | undefined) => { if (selected) { selected.releaseValue = v ?? 0; commitField('momentary') } }" />
              </el-form-item>
              <el-form-item v-if="selected.type === 'jog'" :label="$t('hmi.maxHoldMs')">
                <el-input-number :model-value="selected.maxHoldMs ?? 5000" :min="500" :max="30000" :step="500" data-test="node-max-hold" @update:model-value="(v: number | undefined) => { if (selected) { selected.maxHoldMs = v ?? 5000; commitField('momentary') } }" />
              </el-form-item>
              <el-form-item v-else :label="$t('hmi.pulseMs')">
                <el-input-number :model-value="selected.pulseMs ?? 500" :min="100" :max="5000" :step="100" data-test="node-pulse-ms" @update:model-value="(v: number | undefined) => { if (selected) { selected.pulseMs = v ?? 500; commitField('momentary') } }" />
              </el-form-item>
            </div>
            <p class="field-hint">{{ $t('hmi.momentaryHint') }}</p>
            <el-alert
              v-if="jogConfirmWarning"
              type="warning"
              :closable="false"
              show-icon
              class="field-hint"
              data-test="jog-confirm-warning"
              :title="$t('hmi.momentaryConfirmWarning')"
            />
          </template>
          <template v-if="controlRangeTypes.includes(selected.type)">
            <div class="field-pair" data-field="range">
              <el-form-item :label="fieldLabel($t('screenDesignerView.rangeLow'), selected.unit)" :error="fieldError('range')"><el-input-number v-model="selected.min" :controls="false" :step="1" @change="commitField('min')" /></el-form-item>
              <el-form-item :label="fieldLabel($t('screenDesignerView.rangeHigh'), selected.unit)"><el-input-number v-model="selected.max" :controls="false" :step="1" @change="commitField('max')" /></el-form-item>
            </div>
            <el-form-item :error="fieldError('decimals')" data-field="decimals">
              <template #label><FieldLabel :label="$t('screenDesignerView.decimals')" :help="$t('screenDesignerView.helpDecimals')" /></template>
              <el-input-number v-model="selected.decimals" :min="0" :max="6" :step="1" @change="commitField('decimals')" />
            </el-form-item>
            <el-form-item data-field="unit">
              <template #label><FieldLabel :label="$t('screenDesignerView.unit')" :help="$t('screenDesignerView.helpUnit')" /></template>
              <el-input v-model="selected.unit" maxlength="32" />
            </el-form-item>
          </template>
          <el-form-item v-if="selected.type === 'slider'">
            <template #label><FieldLabel :label="$t('screenDesignerView.activeThreshold')" :help="$t('screenDesignerView.helpThreshold')" /></template>
            <el-input-number v-model="selected.activeThreshold" :controls="false" :step="0.1" @change="commitField('threshold')" />
          </el-form-item>
          <el-form-item :label="$t('screenDesignerView.alarmStateTag')" data-field="alarm">
            <TagSelect v-model="selected.alarmTagId" :tags="tags" :devices="devices" :values="tagValues" :remote="!embedded && tags.length > 400" :label-formatter="tagLabel" :aria-label="$t('screenDesignerView.alarmStateTag')" data-test="node-alarm-tag" @change="commit" />
            <p v-if="tagLiveText(selected.alarmTagId)" class="tag-live-row" :class="tagLiveClass(selected.alarmTagId)" :title="tagLiveTitle(selected.alarmTagId)">{{ $t('screenDesignerView.currentValue') }} · {{ tagLiveText(selected.alarmTagId) }}</p>
          </el-form-item>
        </template>
        <template v-else>
          <el-form-item :label="$t('screenDesignerView.alarmStateTag')" data-field="alarm">
            <TagSelect v-model="selected.alarmTagId" :tags="tags" :devices="devices" :values="tagValues" :remote="!embedded && tags.length > 400" :label-formatter="tagLabel" :aria-label="$t('screenDesignerView.alarmStateTag')" data-test="node-alarm-tag" @change="commit" />
            <p v-if="tagLiveText(selected.alarmTagId)" class="tag-live-row" :class="tagLiveClass(selected.alarmTagId)" :title="tagLiveTitle(selected.alarmTagId)">{{ $t('screenDesignerView.currentValue') }} · {{ tagLiveText(selected.alarmTagId) }}</p>
          </el-form-item>
          <el-form-item :label="$t('screenDesignerView.inputTag')" :error="fieldError('tags')" data-field="tags">
            <TagSelect v-model="selected.tagId" :tags="tags" :devices="devices" :values="tagValues" :remote="!embedded && tags.length > 400" :label-formatter="tagLabel" :aria-label="$t('screenDesignerView.inputTag')" @change="bindingChanged" />
            <p v-if="tagLiveText(selected.tagId, selected.unit)" class="tag-live-row" :class="tagLiveClass(selected.tagId)" :title="tagLiveTitle(selected.tagId)">{{ $t('screenDesignerView.currentValue') }} · {{ tagLiveText(selected.tagId, selected.unit) }}</p>
          </el-form-item>
          <el-form-item>
            <template #label><FieldLabel :label="$t('screenDesignerView.unit')" :help="$t('screenDesignerView.helpUnit')" /></template>
            <el-input v-model="selected.unit" maxlength="32" />
          </el-form-item>
          <div class="field-pair" data-field="range">
            <el-form-item :label="fieldLabel($t('screenDesignerView.rangeLow'), selected.unit)" :error="fieldError('range')"><el-input-number v-model="selected.min" :controls="false" :step="1" @change="commitField('min')" /></el-form-item>
            <el-form-item :label="fieldLabel($t('screenDesignerView.rangeHigh'), selected.unit)"><el-input-number v-model="selected.max" :controls="false" :step="1" @change="commitField('max')" /></el-form-item>
          </div>
          <el-form-item :error="fieldError('decimals')" data-field="decimals">
            <template #label><FieldLabel :label="$t('screenDesignerView.decimals')" :help="$t('screenDesignerView.helpDecimals')" /></template>
            <el-input-number v-model="selected.decimals" :min="0" :max="6" :step="1" @change="commitField('decimals')" />
          </el-form-item>
          <el-form-item>
            <template #label><FieldLabel :label="$t('screenDesignerView.activeThreshold')" :help="$t('screenDesignerView.helpThreshold')" /></template>
            <el-input-number v-model="selected.activeThreshold" :controls="false" :step="0.1" @change="commitField('threshold')" />
          </el-form-item>
        </template>
        </details>
        <details v-if="hasActionSection" class="prop-group" open data-test="property-group-action">
          <summary>{{ $t('screenDesignerView.groupAction') }}<el-button class="group-reset" link size="small" :title="$t('screenDesignerView.resetActionHelp')" data-test="property-reset-action" @click.stop.prevent="resetAction">{{ $t('screenDesignerView.restoreDefaults') }}</el-button></summary>
          <el-form-item :label="$t('screenDesignerView.action')" :error="fieldError('action')" data-field="action">
            <el-select v-model="selected.action.type" :aria-label="$t('screenDesignerView.clickAction')" @change="setActionType">
              <el-option :label="$t('screenDesignerView.noAction')" value="none" />
            <el-option :label="$t('screenDesignerView.navigateToScreen')" value="navigate" /><el-option :label="$t('screenDesignerView.popupScreen')" value="popup" /><el-option :label="$t('screenDesignerView.controlWrite')" value="command" />
            <el-option :label="$t('hmi.sequence')" value="sequence" /><el-option :label="$t('hmi.recipeAction')" value="recipe" /><el-option :label="$t('hmi.scriptAction')" value="script" /></el-select></el-form-item>
          <el-form-item v-if="['navigate', 'popup'].includes(selected.action.type)" :label="$t('screenDesignerView.targetScreen')"><el-select v-model="selected.action.screenId" filterable @change="commit">
            <el-option v-for="screen in screens" :key="screen.id" :value="screen.id" :label="$t('screenDesignerView.screenOptionLabel', [screen.name, screen.publishedRevision ? '' : $t('screenDesignerView.unpublished')])" /></el-select></el-form-item>
          <el-form-item v-if="selected.action.type === 'sequence'" :label="$t('hmi.sequence')" :error="fieldError('action')">
            <el-select v-model="selected.action.sequenceId" filterable :placeholder="$t('hmi.sequencePick')" data-test="node-action-sequence" @change="commit">
              <el-option v-for="sequence in sequences" :key="sequence.id" :value="sequence.id" :label="`${sequence.name} · ${sequence.steps.length}`" />
            </el-select>
            <p class="field-hint">{{ $t('hmi.sequenceActionHint') }}</p>
          </el-form-item>
          <el-form-item v-if="selected.action.type === 'script'" :label="$t('hmi.scriptAction')" :error="fieldError('action')">
            <el-select v-model="selected.action.jobId" filterable :placeholder="$t('hmi.scriptPick')" data-test="node-action-script" @change="commit">
              <el-option v-for="item in calcJobs" :key="item.job.id" :value="item.job.id" :label="item.job.publishedRevision ? item.job.name : `${item.job.name} · ${$t('screenDesignerView.unpublished')}`" />
            </el-select>
            <p class="field-hint">{{ $t('hmi.scriptActionHint') }}</p>
          </el-form-item>
          <el-form-item v-if="selected.action.type === 'script'" :label="$t('hmi.scriptArgument')">
            <el-input-number v-model="selected.action.value" :controls="false" :step="1" data-test="node-action-script-value" @change="commitField('action-value')" />
          </el-form-item>
          <el-form-item v-if="selected.action.type === 'recipe'" :label="$t('hmi.recipe')" :error="fieldError('action')">
            <el-select v-model="selected.action.recipeId" filterable :placeholder="$t('hmi.recipePick')" data-test="node-action-recipe" @change="commit">
              <el-option v-for="recipe in recipes" :key="recipe.id" :value="recipe.id" :label="`${recipe.name} · v${recipe.version}（${recipe.templateName}）`" />
            </el-select>
            <p class="field-hint">{{ $t('hmi.recipeActionHint') }}</p>
          </el-form-item>
          <template v-if="selected.action.type === 'command'">
            <el-form-item :label="$t('screenDesignerView.outputTag')">
              <TagSelect v-model="selected.action.tagId" :tags="tags" :devices="devices" :values="tagValues" writable :remote="!embedded && tags.length > 400" :label-formatter="tagLabel" :aria-label="$t('screenDesignerView.outputTag')" @change="commit" />
              <p v-if="tagLiveText(selected.action.tagId)" class="tag-live-row" :class="tagLiveClass(selected.action.tagId)" :title="tagLiveTitle(selected.action.tagId)">{{ $t('screenDesignerView.currentValue') }} · {{ tagLiveText(selected.action.tagId) }}</p>
            </el-form-item>
            <el-form-item>
              <template #label><FieldLabel :label="$t('screenDesignerView.valueToWrite')" :help="$t('screenDesignerView.helpActionValue')" /></template>
              <el-input-number v-model="selected.action.value" :controls="false" :step="1" @change="commitField('action-value')" />
            </el-form-item>
            <p class="muted tiny">{{ $t('screenDesignerView.previewControlHint') }}</p>
          </template>
        </details>
      </template>
      <template v-else>
        <p class="muted">{{ $t('screenDesignerView.canvasInteractionHint') }}</p>
      </template>
    </el-form>
    <el-button class="mobile-panel-done" type="primary" size="small" data-test="close-property-panel-done" @click="closePanel">{{ $t('screenDesignerView.done') }}</el-button>
  </div>
</template>

<script setup lang="ts">
import { computed, ref, onMounted } from 'vue'
import { useI18n } from 'vue-i18n'
import type { ScreenAction, ScreenAnimation, ScreenChartOptions, ScreenNode } from '../screens/model'
import type { DesignerPanelApi } from '../screens/designerPanelApi'
import { hasFeature, typesWith } from '../screens/nodeSpecs'
import { SCREEN_VARIABLE_NAME } from '../screens/expression'
import ColorField from './ColorField.vue'
import FieldLabel from './FieldLabel.vue'
import TagSelect from './TagSelect.vue'
import { Close, Delete, Plus, QuestionFilled, Upload } from '@element-plus/icons-vue'
import { tr } from '../i18n'

import { controlApi } from '../api/control'
import { shouldWarnMomentaryConfirm } from '../screens/momentaryConfirm'
import { textParamKeys } from '../screens/templateParams'
import { useHmiComponentsStore } from '../stores/hmiComponents'
import {
  effectiveHmiParams, hmiBindingLabel, hmiComponentDescription, hmiComponentName, hmiParamLabel,
  type HmiComponentBindingDefinition, type HmiComponentParamDefinition
} from '../screens/hmiComponents'

const props = defineProps<{ api: DesignerPanelApi }>()
// 锁定保护：单个锁定图元整表单只读；多选时跳过锁定图元并提示。
const formDisabled = computed(() => selectedNodes.value.length === 1 ? !!selected.value?.locked : selectedNodes.value.length > 1 && selectedNodes.value.every(node => node.locked))
const lockedSelectedCount = computed(() => selectedNodes.value.filter(node => node.locked).length)
const templateVersionOptions = computed(() => {
  const item = templates.value.find(template => template.key === selected.value?.templateKey)
  const latest = item?.latestVersion ?? 0
  return Array.from({ length: latest }, (_, index) => latest - index)
})
const selectedTemplateTextParams = computed(() => {
  if (selected.value?.type !== 'template') return []
  const item = templates.value.find(template => template.key === selected.value?.templateKey)
  return item ? textParamKeys(item.document) : []
})
function setTemplateParam(key: string, value: string): void {
  const node = selected.value
  if (!node || node.locked) return
  const params = { ...(node.params ?? {}) }
  if (value.trim()) params[key] = value; else delete params[key]
  node.params = Object.keys(params).length ? params : null
  commitField(`param-${key}`)
}
// 修改模板后把占位符/文字参数同步到本画面的所有同模板实例（保留已绑测点与已填参数，跳过锁定实例）。
function syncAllInstances(): void {
  const node = selected.value
  if (!node || node.locked || node.type !== 'template') return
  const item = templates.value.find(template => template.key === node.templateKey)
  if (!item) return
  const keys = textParamKeys(item.document)
  for (const target of document.value.nodes) {
    if (target.type !== 'template' || target.templateKey !== node.templateKey || target.locked) continue
    const old = new Map((target.bindings ?? []).map(binding => [binding.key, binding.tagId]))
    target.bindings = (item.placeholders ?? []).map(key => ({ key, tagId: old.get(key) ?? null }))
    const params: Record<string, string> = {}
    for (const key of keys) { const value = target.params?.[key]; if (value) params[key] = value }
    target.params = Object.keys(params).length ? params : null
    target.templateVersion = null
  }
  commitField('sync-instances')
}
const {
  selected, selectedNodes, selectedIds, document, embedded,
  tags, devices, tagValues, tagValuesError, screens, sequences, calcJobs, recipes, recipeTemplates,
  recipeCatalogError, recipeTemplateCatalogError, sequenceCatalogError, scriptCatalogError,
  typeLabel, tagLabel, selectedIssues, selectedChangedCount, selectedNodeChanged, focusField, fieldError, closePanel,
  commonOf, mixedOf, commonAction, mixedAction, applyAll, applyNumber, applyAction,
  setBatchActionType, setActionType, syncBindings, batchActionType, batchShowsTarget, batchShowsCommand, batchShowFontSize,
  arrangeOperations, arrange,
  resetAppearance, resetData, resetAction, resetAnimation,
  showEnglishText, englishText, builtinSymbols, userSymbols, templates, symbolName,
  showFontSize, defaultFontSizes, commit, commitField,
  showStyleSection, showTextStyle, setAlign, setStyleFlag, showShapeStyle, setStyleNumber,
  hasTypeSection, hasDataSection, hasActionSection, isControlSelected,
  tagLiveText, tagLiveClass, tagLiveTitle,
  pipeEnds, pipePorts, pipeEndUpdates, pipePortUpdates, addPipePoint,
  stateLimit, addCommonStates, addState, setResetTag, addPanelCommand,
  multiTagTypes, animationSummary, setAnimType, setAnimField,
  controlRangeTypes, fieldLabel, setControlTag, syncControlTag, bindingChanged, resizeCanvas
} = props.api

const { locale } = useI18n()
const hmiComponents = useHmiComponentsStore()
const selectedHmiPackage = computed(() => selected.value?.type === 'component'
  ? hmiComponents.resolve(selected.value.componentKey, selected.value.componentVersion) : undefined)
const selectedHmiActive = computed(() => selected.value?.type === 'component'
  ? hmiComponents.resolve(selected.value.componentKey) : undefined)
const componentVersionOptions = computed(() => selected.value?.type === 'component'
  ? hmiComponents.versionsOf(selected.value.componentKey) : [])
const componentThemeOptions = computed(() => {
  const manifest = selectedHmiPackage.value?.manifest
  if (!manifest) return []
  return [...new Set(['light', 'dark', ...Object.keys(manifest.themes ?? {})])]
})
const selectedMinWidth = computed(() => selected.value?.type === 'component'
  ? selectedHmiPackage.value?.manifest.size.minWidth ?? 16 : 16)
const selectedMinHeight = computed(() => selected.value?.type === 'component'
  ? selectedHmiPackage.value?.manifest.size.minHeight ?? 16 : 16)
const selectedComponentParams = computed<Record<string, string | number | boolean>>(() => selected.value?.type === 'component' && selectedHmiPackage.value
  ? effectiveHmiParams(selected.value, selectedHmiPackage.value.manifest) : {})
function setComponentVersion(value: string | number | boolean | undefined): void {
  if (!selected.value) return
  selected.value.componentVersion = typeof value === 'string' && value ? value : null
  commitField('componentVersion')
}
function setComponentTheme(value: string | number | boolean | undefined): void {
  if (!selected.value) return
  selected.value.componentTheme = typeof value === 'string' && value ? value : null
  commitField('componentTheme')
}
function componentThemeLabel(name: string): string {
  if (name === 'light') return tr('hmiComponent.themeLight')
  if (name === 'dark') return tr('hmiComponent.themeDark')
  return name
}
function componentParamText(key: string): string {
  const value = selectedComponentParams.value[key]
  return typeof value === 'string' ? value : value == null ? '' : String(value)
}
function componentParamNumber(key: string): number | undefined {
  const value = selectedComponentParams.value[key]
  return typeof value === 'number' ? value : undefined
}
function componentParamBool(key: string): boolean { return selectedComponentParams.value[key] === true }
function componentParamColor(key: string): string {
  const value = selectedComponentParams.value[key]
  return typeof value === 'string' && /^#[0-9a-fA-F]{6}$/.test(value) ? value : '#63e6be'
}
function setComponentParam(key: string, value: string | number | boolean): void {
  const node = selected.value
  if (!node) return
  node.componentParams = { ...(node.componentParams ?? {}), [key]: value }
  commitField(`param-${key}`)
}
function componentParamHint(param: HmiComponentParamDefinition): string {
  const parts: string[] = [param.required ? tr('hmiComponent.required') : tr('hmiComponent.optional')]
  if (param.min != null || param.max != null) parts.push(`${param.min ?? '-∞'} ~ ${param.max ?? '+∞'}`)
  if (param.minLength != null || param.maxLength != null) parts.push(`${param.minLength ?? 0} ~ ${param.maxLength ?? '∞'}`)
  if (param.description) parts.push(param.description)
  return parts.join(' · ')
}
function componentBindingTagId(key: string): number | null {
  return selected.value?.componentBindings?.find(binding => binding.key === key)?.tagId ?? null
}
function setComponentBinding(key: string, tagId: number | null | undefined): void {
  const node = selected.value
  if (!node) return
  const bindings = [...(node.componentBindings ?? [])]
  const existing = bindings.find(binding => binding.key === key)
  if (existing) existing.tagId = tagId ?? null
  else bindings.push({ key, tagId: tagId ?? null })
  node.componentBindings = bindings
  commitField(`binding-${key}`)
}
function componentBindingHint(binding: HmiComponentBindingDefinition): string {
  const parts: string[] = [binding.required ? tr('hmiComponent.required') : tr('hmiComponent.optional')]
  if (binding.dataTypes?.length) parts.push(tr('hmiComponent.supportedTypes', [binding.dataTypes.join(', ')]))
  return parts.join(' · ')
}

function addStyleClass(): void {
  const classes = document.value.styleClasses ?? (document.value.styleClasses = {})
  let index = 1
  while (classes[`style${index}`]) index++
  classes[`style${index}`] = { color: '#7394b8', activeColor: '#34d399', fontSize: 16 }
  commitField('styleClasses')
}
function setStyleClassValue(name: string, key: 'color' | 'fontSize', value: string | number | undefined): void {
  const style = document.value.styleClasses?.[name]
  if (!style) return
  if (key === 'color' && typeof value === 'string') style.color = value
  if (key === 'fontSize' && typeof value === 'number') style.fontSize = value
  commitField('styleClasses')
}
function removeStyleClass(name: string): void {
  const classes = document.value.styleClasses
  if (!classes) return
  delete classes[name]
  if (selected.value?.styleClass === name) selected.value.styleClass = null
  commitField('styleClasses')
}

// 画面变量：文本表达式 ${变量名} 的取值来源；发布前检查会校验引用的变量是否已定义。
const newVariableName = ref(''), newVariableValue = ref(''), variableError = ref('')
function addVariable(): void {
  const name = newVariableName.value.trim()
  variableError.value = ''
  if (!SCREEN_VARIABLE_NAME.test(name)) { variableError.value = tr('screenDesignerView.variableNameInvalid'); return }
  const variables = document.value.variables ?? (document.value.variables = {})
  if (Object.prototype.hasOwnProperty.call(variables, name)) { variableError.value = tr('screenDesignerView.variableExists'); return }
  variables[name] = newVariableValue.value
  newVariableName.value = ''; newVariableValue.value = ''
  commitField('variables')
}
function setVariableValue(name: string, value: string): void {
  const variables = document.value.variables
  if (!variables || !Object.prototype.hasOwnProperty.call(variables, name)) return
  variables[name] = value
  commitField('variables')
}
function removeVariable(name: string): void {
  const variables = document.value.variables
  if (!variables) return
  delete variables[name]
  if (!Object.keys(variables).length) document.value.variables = null
  variableError.value = ''
  commitField('variables')
}

const confirmTagIds = ref(new Set<number>())
const jogConfirmWarning = computed(() => shouldWarnMomentaryConfirm(selected.value?.type, selected.value?.action.tagId, confirmTagIds.value))
onMounted(() => {
  void controlApi.points().then(points => {
    confirmTagIds.value = new Set(points.filter(point => point.requireConfirm).map(point => point.tagId))
  }).catch(() => { /* 警告是尽力而为，加载失败时不误报 */ })
})

const imageInput = ref<HTMLInputElement>()
const imageUploading = ref(false)
const imageError = ref('')
const MAX_IMAGE_BYTES = 512 * 1024
const MAX_IMAGE_CHARS = 700_000
const MAX_IMAGE_SIDE = 4096
const IMAGE_TYPES = ['image/png', 'image/jpeg', 'image/webp', 'image/gif']
function isDataImage(value: string | null | undefined): boolean { return !!value && value.startsWith('data:image/') }
function setAllowExternalImages(value: string | number | boolean): void {
  document.value.allowExternalImages = !!value
  commitField('allowExternalImages')
}
function clearImage(): void {
  if (!selected.value) return
  imageError.value = ''
  selected.value.text = ''
  commit()
}
function readImage(file: File): Promise<string> {
  return new Promise((resolve, reject) => {
    const reader = new FileReader()
    reader.onload = () => resolve(String(reader.result ?? ''))
    reader.onerror = () => reject(reader.error)
    reader.readAsDataURL(file)
  })
}
function measureImage(src: string): Promise<{ width: number; height: number }> {
  return new Promise((resolve, reject) => {
    const image = new Image()
    image.onload = () => resolve({ width: image.naturalWidth, height: image.naturalHeight })
    image.onerror = reject
    image.src = src
  })
}
async function onImageFile(event: Event): Promise<void> {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  const node = selected.value
  input.value = ''
  if (!file || !node) return
  imageError.value = ''
  if (!IMAGE_TYPES.includes(file.type)) { imageError.value = tr('screenImageUx.typeError'); return }
  if (file.size > MAX_IMAGE_BYTES) { imageError.value = tr('screenImageUx.sizeError'); return }
  imageUploading.value = true
  try {
    const data = await readImage(file)
    if (data.length > MAX_IMAGE_CHARS) { imageError.value = tr('screenImageUx.sizeError'); return }
    const size = await measureImage(data).catch(() => null)
    if (!size) { imageError.value = tr('screenImageUx.readError'); return }
    if (size.width > MAX_IMAGE_SIDE || size.height > MAX_IMAGE_SIDE) { imageError.value = tr('screenImageUx.dimensionError'); return }
    node.text = data
    commit()
  } catch {
    imageError.value = tr('screenImageUx.readError')
  } finally {
    imageUploading.value = false
  }
}

const chartOptionTypes = typesWith('chartOptions')
const chartTargetTypes = typesWith('chartTarget')
function defaultTableColumns(node: ScreenNode | undefined): string[] {
  if (!node) return []
  return node.type === 'history-table' ? ['name', 'last', 'min', 'max', 'avg'] : ['name', 'value', 'unit']
}
const tableColumnChoices = computed(() => {
  const node = selected.value
  if (!node) return []
  return node.type === 'history-table'
    ? [{ key: 'name', labelKey: 'model.tag' }, { key: 'last', labelKey: 'model.latest' }, { key: 'min', labelKey: 'model.min' }, { key: 'max', labelKey: 'model.max' }, { key: 'avg', labelKey: 'model.avg' }]
    : [{ key: 'name', labelKey: 'model.tag' }, { key: 'value', labelKey: 'model.value' }, { key: 'unit', labelKey: 'model.unit' }]
})
function setTableColumns(keys: (string | number)[]): void {
  const node = selected.value
  if (!node || keys.length === 0) return
  node.tableColumns = keys.map(String)
  commitField('tableColumns')
}
function updateGaugeBand(index: number, key: 'from' | 'to' | 'color', value: number | string | undefined): void {
  const node = selected.value
  if (!node || value === undefined) return
  const band = node.gaugeBands?.[index]
  if (!band) return
  if (key === 'color') band.color = String(value)
  else band[key] = Number(value)
  commitField('gaugeBands')
}
function addGaugeBand(): void {
  const node = selected.value
  if (!node || (node.gaugeBands?.length ?? 0) >= 6) return
  node.gaugeBands = [...(node.gaugeBands ?? []), { from: node.min, to: node.max, color: '#34d399' }]
  commitField('gaugeBands')
}
function removeGaugeBand(index: number): void {
  const node = selected.value
  if (!node?.gaugeBands) return
  node.gaugeBands.splice(index, 1)
  commitField('gaugeBands')
}
function toggleSetpoint(value: string | number | boolean | undefined): void {
  const node = selected.value
  if (!node) return
  node.setpoint = value ? Number(((node.min + node.max) / 2).toFixed(node.decimals)) : null
  commitField('setpoint')
}
function setChartOption<K extends keyof ScreenChartOptions>(key: K, value: ScreenChartOptions[K]): void {
  const node = selected.value
  if (!node) return
  node.chartOptions = { ...(node.chartOptions ?? {}), [key]: value }
  commitField(`chart-${key}`)
}
function addChartTarget(): void {
  const node = selected.value
  if (!node || (node.chartOptions?.targetLines?.length ?? 0) >= 4) return
  node.chartOptions = { ...(node.chartOptions ?? {}), targetLines: [...(node.chartOptions?.targetLines ?? []), { value: node.max, color: '#e03131', label: '' }] }
  commitField('chartTarget')
}
function updateChartTarget(index: number, key: 'value' | 'color' | 'label', value: number | string | undefined): void {
  const node = selected.value
  const line = node?.chartOptions?.targetLines?.[index]
  if (!node || !line || value === undefined) return
  if (key === 'value') line.value = Number(value)
  else if (key === 'color') line.color = String(value)
  else line.label = String(value)
  commitField('chartTarget')
}
function removeChartTarget(index: number): void {
  const node = selected.value
  if (!node?.chartOptions?.targetLines) return
  node.chartOptions.targetLines.splice(index, 1)
  commitField('chartTarget')
}
</script>

<style scoped>
.section-title { position: sticky; top: 0; z-index: 2; display: flex; align-items: flex-start; justify-content: space-between; gap: 8px; padding-bottom: 8px; margin-bottom: 10px; background: var(--scada-panel); border-bottom: 1px solid var(--scada-border); font-weight: 600; color: var(--scada-text); }
.section-title small { display: block; color: var(--scada-text-muted); font-weight: 400; font-size: 11px; margin-top: 4px; }
.property-heading-text { min-width: 0; }
.group-reset { margin-left: 8px; font-weight: 400; }
.field-help { color: var(--scada-text-muted); font-size: 13px; cursor: help; }
p { font-size: 12px; line-height: 1.8; }
.hmi-config-row { display: flex; gap: 5px; margin-bottom: 8px; align-items: center; }
.hmi-config-row .el-input-number { flex: 1; width: 0; min-width: 0; }
.hmi-state-row { display: grid; grid-template-columns: 52px minmax(0, 1fr) 30px 28px; gap: 4px; margin: 8px 0; align-items: center; }
.hmi-state-row .el-input-number { width: 100%; }
.hmi-state-row .el-button { padding: 5px; }
.hmi-command-row { padding: 8px 0; border-bottom: 1px solid var(--el-border-color); margin-bottom: 8px; }
.hmi-component-summary { display: grid; gap: 4px; width: 100%; padding: 8px; border: 1px solid var(--scada-border); border-radius: 6px; background: var(--scada-panel-muted); }
.hmi-component-summary-head { display: flex; flex-wrap: wrap; align-items: center; gap: 6px; }
.hmi-component-summary-head strong { font-size: 13px; color: var(--scada-text); }
.hmi-component-summary .field-hint { margin: 0; }
.hmi-component-contract { display: grid; gap: 6px; margin: 0; }
.hmi-component-contract > div { display: grid; grid-template-columns: 72px minmax(0, 1fr); gap: 8px; align-items: baseline; }
.hmi-component-contract dt { color: var(--scada-text-muted); font-size: 11px; }
.hmi-component-contract dd { margin: 0; color: var(--scada-text-secondary); font-size: 11px; overflow-wrap: anywhere; }
.mono { font-family: ui-monospace, SFMono-Regular, Consolas, monospace; overflow-wrap: anywhere; }
.gauge-band-row { display: grid; grid-template-columns: minmax(0, 1fr) minmax(0, 1fr) 30px 28px; gap: 4px; margin: 8px 0; align-items: center; }
.gauge-band-row .el-input-number { width: 100%; }
.gauge-band-row .el-button { padding: 5px; }
.chart-target-row { display: grid; grid-template-columns: minmax(0, 1fr) 30px minmax(0, 1.2fr) 28px; gap: 4px; margin: 8px 0; align-items: center; }
.chart-target-row .el-input-number { width: 100%; }
.chart-target-row .el-button { padding: 5px; }
.style-flags { display: flex; flex-wrap: wrap; gap: 2px 12px; margin-bottom: 6px; }
.field-pair { display: grid; grid-template-columns: 1fr 1fr; gap: 10px; }
.field-pair :deep(.el-input-number) { width: 100%; }
.node-issues { margin-bottom: 12px; padding: 8px 10px; border: 1px solid var(--el-color-danger-light-5); border-radius: 6px; background: var(--el-color-danger-light-9); }
.node-issues-title { margin: 0 0 4px; color: var(--el-color-danger); font-size: 12px; font-weight: 600; }
.node-issue { display: block; width: 100%; padding: 2px 0; border: 0; background: transparent; color: var(--el-color-danger); font: inherit; font-size: 12px; line-height: 1.6; text-align: left; cursor: pointer; }
.node-issue:hover { text-decoration: underline; }
.field-error { margin: 4px 0 8px; color: var(--el-color-danger); font-size: 12px; line-height: 1.6; }
.field-hint { margin: 4px 0 0; color: var(--scada-text-muted); font-size: 11px; line-height: 1.6; }
.field-focus { outline: 2px solid var(--scada-primary); outline-offset: 2px; border-radius: 4px; }
.mixed-value { color: var(--scada-text-muted); font-weight: 400; }
.tag-live-row { margin: 4px 0 0; font-size: 11px; line-height: 1.6; color: var(--scada-text-muted); }
.tag-live-row.q-Good { color: var(--scada-text); }
.tag-live-row.q-Uncertain { color: var(--el-color-warning); }
.tag-live-row.q-Bad, .tag-live-row.q-CommFailure { color: var(--el-color-danger); }
.tag-values-error { color: var(--el-color-warning); font-weight: 400; }
.state-preview { display: flex; flex-wrap: wrap; gap: 4px; margin: 6px 0 4px; }
.state-chip { display: inline-flex; align-items: center; gap: 4px; padding: 2px 6px; border: 1px solid var(--scada-border); border-radius: 10px; font-size: 11px; line-height: 1.5; color: var(--scada-text-secondary); }
.state-chip i { width: 8px; height: 8px; border-radius: 50%; }
.animation-summary { margin: 4px 0 0; font-size: 11px; line-height: 1.6; color: var(--scada-text-muted); }
.prop-group { margin-top: 6px; border-top: 1px solid var(--scada-border); }
.prop-group > summary { padding: 8px 0 6px; font-size: 12px; font-weight: 600; color: var(--scada-text); cursor: pointer; }
.prop-group[open] > summary { margin-bottom: 4px; }
.align-grid { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 6px; }
.align-grid .el-button { margin-left: 0; }
.mobile-panel-close, .mobile-panel-done { display: none; }
.hidden-file { display: none; }
.image-upload { margin-top: 6px; }
.image-preview { max-width: 100%; max-height: 120px; overflow: hidden; border: 1px solid var(--scada-border); border-radius: 4px; padding: 4px; background: var(--scada-panel-muted); }
.image-preview img { display: block; max-width: 100%; max-height: 110px; object-fit: contain; }
@media (max-width: 900px) { .mobile-panel-close { display: inline-flex; flex-shrink: 0; } .mobile-panel-done { display: flex; width: 100%; margin-top: 14px; position: sticky; bottom: 0; } }
</style>
