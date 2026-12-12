<template>
  <el-alert class="template-safety" type="info" :closable="false" show-icon :title="$t('templateSafety.title')">
    <p>{{ $t('templateSafety.body') }}</p>
    <p class="tiny muted">{{ $t('templateSafety.dangerous') }}</p>
  </el-alert>
</template>

<style scoped>
.template-safety { margin-bottom: 12px; }
.template-safety p { margin: 2px 0; line-height: 1.55; }
</style>