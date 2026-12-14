<script setup lang="ts">
// The details of one time ticker in a panel on the right: what it is, what happened, its request, its chain and what
// can be done with it. On a wide screen the panel sits beside the list, so the list stays usable; on a narrow one it
// opens over the list. The list owns the actions: the panel only asks for them.
import { computed, nextTick, onUnmounted, ref, watch } from 'vue'
import { useDisplay } from 'vuetify'
import type { GetTimeTickerResponse } from '@/http/services/types/timeTickerService.types'
import { tickerService } from '@/http/services/tickerService'
import { checkJson } from '@/utilities/jsonText'
import { copyText } from '@/utilities/clipboard'
import { formatDate } from '@/utilities/dateTimeParser'
import { runConditionLabel } from '@/utilities/runConditions'
import { attemptText, PANEL_BESIDE_LIST_MIN_WIDTH } from '@/utilities/jobDetail'
import { Status } from '@/http/services/types/base/baseHttpResponse.types'

const props = defineProps<{
  open: boolean
  /** The id asked for; set while the job is not (or no longer) on the page. */
  jobId: string | null
  job: GetTimeTickerResponse | null
  parent: GetTimeTickerResponse | null
  timeZone?: string
  statusColor: (job: GetTimeTickerResponse) => string
  statusLabel: (job: GetTimeTickerResponse) => string
  canEdit: boolean
  isRunning: boolean
  runningAgain: boolean
  canForceDelete: boolean
}>()

const emit = defineEmits<{
  (e: 'close'): void
  (e: 'open-job', id: string): void
  (e: 'edit'): void
  (e: 'duplicate'): void
  (e: 'run-again'): void
  (e: 'cancel'): void
  (e: 'delete'): void
  (e: 'push-match-type', matchType: number): void
}>()

const { width } = useDisplay()
// Beside the list from 1280 px; below that the list would be too narrow, so the panel opens over it.
const wide = computed(() => width.value >= PANEL_BESIDE_LIST_MIN_WIDTH)
const panelWidth = computed(() => (wide.value ? 480 : Math.min(520, width.value)))

const heading = ref<HTMLElement | null>(null)
const copied = ref(false)

// The request is loaded when a job is shown; a slow answer for a job no longer shown is ignored.
const getRequest = tickerService.getRequestData()
const requestText = ref<string | null>(null)
const requestLoading = ref(false)
const requestFailed = ref(false)

watch(
  () => (props.open ? props.job?.id : undefined),
  async (id) => {
    requestText.value = null
    requestFailed.value = false
    copied.value = false
    if (!id) return
    requestLoading.value = true
    try {
      const res = await getRequest.requestAsync(id, 1)
      if (props.job?.id !== id) return
      requestText.value = res?.result ?? null
      if (res?.matchType !== undefined) emit('push-match-type', res.matchType)
    } catch {
      if (props.job?.id === id) requestFailed.value = true
    } finally {
      if (props.job?.id === id) requestLoading.value = false
    }
  },
  { immediate: true },
)

const requestShown = computed(() => {
  if (!requestText.value) return null
  const check = checkJson(requestText.value)
  return check.valid ? check.formatted : requestText.value
})

// Focus goes to the heading when the panel opens or shows another job, so a keyboard or screen reader user lands in
// it; when the panel closes, focus goes back to what opened it (the name in the list), if that is still on the page.
// The panel opens through the page address, which Vue Router changes on the next tick: the opener is read then.
let opener: HTMLElement | null = null
let shownId: string | null = null
const nameInList = (id: string | null) =>
  id ? document.querySelector<HTMLElement>(`.function-open[data-job-id="${CSS.escape(id)}"]`) : null
watch(
  () => [props.open, props.job?.id ?? props.jobId] as const,
  async ([open], previous) => {
    const wasOpen = previous?.[0] ?? false
    if (!open) {
      // Opened from a row click there is no opener: the name of the job in the list takes the focus instead.
      // A chain job inside a collapsed chain has no name in the list: focus then only leaves the closed panel.
      if (wasOpen) {
        const target = opener?.isConnected ? opener : nameInList(shownId)
        const active = document.activeElement as HTMLElement | null
        if (target) target.focus()
        else if (active?.closest('.job-detail-panel')) active.blur()
      }
      opener = null
      return
    }
    shownId = props.job?.id ?? props.jobId
    if (!wasOpen) {
      const active = document.activeElement as HTMLElement | null
      opener = active && active !== document.body && !active.closest('.job-detail-panel') ? active : null
    }
    await nextTick()
    heading.value?.focus()
  },
  { immediate: true },
)

// Escape closes the panel, unless a dialog (edit, confirm) is open above it: Escape is that dialog's.
const onKeydown = (e: KeyboardEvent) => {
  if (e.key !== 'Escape' || !props.open || e.defaultPrevented) return
  if (document.querySelector('.v-overlay--active .v-dialog, .v-dialog.v-overlay--active')) return
  emit('close')
}
watch(
  () => props.open,
  (open) => {
    if (open) window.addEventListener('keydown', onKeydown)
    else window.removeEventListener('keydown', onKeydown)
  },
  { immediate: true },
)
onUnmounted(() => window.removeEventListener('keydown', onKeydown))

const date = (value: string | null | undefined) => (value ? formatDate(value, true, props.timeZone) : '')

const copyId = async () => {
  if (!props.job) return
  copied.value = await copyText(props.job.id)
}

// A skipped job shows why it was skipped; any other job with a message shows its error.
const isSkipped = computed(() => props.job?.status === Status[Status.Skipped] || props.job?.status === Status.Skipped)
const message = computed(() => {
  if (!props.job) return null
  if (isSkipped.value && props.job.skippedReason) {
    return { title: 'Why it was skipped', text: props.job.skippedReason, error: false }
  }
  if (props.job.exceptionMessage) return { title: 'Error', text: props.job.exceptionMessage, error: true }
  return null
})
const children = computed(() => props.job?.children ?? [])
</script>

<template>
  <v-navigation-drawer
    :model-value="open"
    location="right"
    :temporary="!wide"
    :scrim="!wide"
    :width="panelWidth"
    disable-route-watcher
    class="job-detail-panel"
    aria-labelledby="job-detail-title"
    @update:model-value="(v: boolean) => !v && emit('close')"
  >
    <div class="panel-body">
      <!-- Header: the job, its id and the close button -->
      <div class="panel-head">
        <div class="head-text">
          <h2 id="job-detail-title" ref="heading" tabindex="-1" class="panel-title">
            {{ job ? job.function : 'Time ticker' }}
          </h2>
          <div v-if="job?.description" class="panel-subtitle">{{ job.description }}</div>
          <div v-if="job" class="job-id">
            <span class="mono">{{ job.id }}</span>
            <v-btn
              size="x-small"
              variant="text"
              :icon="copied ? 'mdi-check' : 'mdi-content-copy'"
              :aria-label="copied ? 'Id copied' : 'Copy the id'"
              :title="copied ? 'Copied' : 'Copy the id'"
              @click="copyId"
            />
          </div>
        </div>
        <v-btn icon="mdi-close" variant="text" size="small" aria-label="Close the details" @click="emit('close')" />
      </div>

      <!-- The job is not in the rows on screen: another page, a filter, or it was deleted -->
      <div v-if="!job" class="panel-section">
        <p class="muted">
          This time ticker is not in the list as it is shown now. It may be on another page, hidden by a filter, or
          deleted.
        </p>
        <v-btn variant="outlined" size="small" @click="emit('close')">Close</v-btn>
      </div>

      <template v-else>
        <!-- Status and actions -->
        <div class="panel-section">
          <v-chip
            size="small"
            class="status-chip"
            :style="{
              backgroundColor: statusColor(job) + '20',
              color: statusColor(job) + ' !important',
              border: '1px solid ' + statusColor(job),
            }"
          >
            {{ statusLabel(job) }}
          </v-chip>

          <div class="actions">
            <v-btn
              size="small"
              variant="tonal"
              color="primary"
              prepend-icon="mdi-play-outline"
              :loading="runningAgain"
              :disabled="runningAgain"
              @click="emit('run-again')"
            >
              Run again
            </v-btn>
            <v-btn v-if="canEdit" size="small" variant="outlined" prepend-icon="mdi-pencil" @click="emit('edit')">
              Edit
            </v-btn>
            <v-btn v-else size="small" variant="outlined" prepend-icon="mdi-content-copy" @click="emit('duplicate')">
              Duplicate
            </v-btn>
            <v-btn v-if="isRunning" size="small" variant="outlined" prepend-icon="mdi-stop" @click="emit('cancel')">
              Cancel
            </v-btn>
            <v-btn size="small" variant="outlined" color="error" prepend-icon="mdi-delete-outline" @click="emit('delete')">
              {{ canForceDelete ? 'Force delete' : 'Delete' }}
            </v-btn>
          </div>
          <p class="hint">
            Run again adds a new time ticker with the same function and request. Only a job that has not started can be
            edited; only a running job can be cancelled.
          </p>
        </div>

        <!-- Error or skip reason, first when there is one -->
        <div v-if="message" class="panel-section">
          <h3 class="section-title">{{ message.title }}</h3>
          <pre class="message" :class="{ error: message.error }">{{ message.text }}</pre>
        </div>

        <!-- Times, attempts, lock -->
        <div class="panel-section">
          <h3 class="section-title">Details</h3>
          <dl class="facts">
            <dt>Execution time</dt>
            <dd>{{ job.executionTimeFormatted || date(job.executionTime) || '—' }}</dd>
            <dt>Executed at</dt>
            <dd>
              {{ job.executedAt || '—' }}<span v-if="job.executedAgo" class="muted"> ({{ job.executedAgo }})</span>
            </dd>
            <dt>Duration</dt>
            <dd>{{ isRunning ? 'Running' : job.durationText || '—' }}</dd>
            <dt>Retries</dt>
            <dd>{{ attemptText(job) }}</dd>
            <dt>Locked by</dt>
            <dd>
              {{ job.lockHolder || '—' }}<span v-if="job.lockHolder && job.lockedAt" class="muted">
                at {{ date(job.lockedAt) }}</span
              >
            </dd>
            <dt>Created</dt>
            <dd>{{ date(job.createdAt) || '—' }}</dd>
            <dt>Updated</dt>
            <dd>{{ date(job.updatedAt) || '—' }}</dd>
          </dl>
        </div>

        <!-- Chain: the job above and the jobs below -->
        <div v-if="parent || children.length" class="panel-section">
          <h3 class="section-title">Chain</h3>
          <div v-if="parent" class="chain-row">
            <span class="muted">Runs after</span>
            <button type="button" class="link" @click="emit('open-job', parent.id)">{{ parent.function }}</button>
            <span class="muted">· {{ runConditionLabel(job.runCondition ?? job.batchRunCondition) }}</span>
          </div>
          <ul v-if="children.length" class="chain-list">
            <li v-for="child in children" :key="child.id">
              <button type="button" class="link" @click="emit('open-job', child.id)">{{ child.function }}</button>
              <span class="muted">{{ runConditionLabel(child.runCondition ?? child.batchRunCondition) }}</span>
              <span class="child-status" :style="{ color: statusColor(child) }">{{ statusLabel(child) }}</span>
            </li>
          </ul>
        </div>

        <!-- Request -->
        <div class="panel-section">
          <h3 class="section-title">Request<span v-if="job.requestType" class="muted"> · {{ job.requestType }}</span></h3>
          <div v-if="requestLoading" class="muted">Loading the request…</div>
          <div v-else-if="requestFailed" class="muted">The request could not be loaded.</div>
          <pre v-else-if="requestShown" class="json">{{ requestShown }}</pre>
          <div v-else class="muted">No request data is defined.</div>
        </div>
      </template>
    </div>
  </v-navigation-drawer>
</template>

<style scoped>
.job-detail-panel {
  background: #2a2a2a !important;
  border-left: 1px solid rgba(255, 255, 255, 0.1) !important;
  color: #e0e0e0;
}
.panel-body {
  padding: 16px 20px 32px;
}
.panel-head {
  display: flex;
  align-items: flex-start;
  gap: 8px;
  padding-bottom: 12px;
  border-bottom: 1px solid rgba(255, 255, 255, 0.1);
}
.head-text {
  flex: 1;
  min-width: 0;
}
.panel-title {
  font-size: 1.125rem;
  font-weight: 700;
  margin: 0;
  overflow-wrap: anywhere;
  outline: none;
}
.panel-subtitle {
  font-size: 0.875rem;
  color: #bdbdbd;
  font-weight: 500;
  margin-top: 2px;
}
.job-id {
  display: flex;
  align-items: center;
  gap: 2px;
  color: #9e9e9e;
  font-size: 0.75rem;
}
.mono,
.json,
.message {
  font-family: 'JetBrains Mono', 'Monaco', 'Consolas', monospace;
}
.panel-section {
  padding: 14px 0;
  border-bottom: 1px solid rgba(255, 255, 255, 0.06);
}
.panel-section:last-child {
  border-bottom: 0;
}
.section-title {
  font-size: 0.875rem;
  font-weight: 600;
  letter-spacing: 0.5px;
  color: #bdbdbd;
  margin: 0 0 8px;
}
.actions {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  margin-top: 12px;
}
.hint,
.muted {
  color: #9e9e9e;
  font-size: 0.8rem;
}
.hint {
  margin: 8px 0 0;
}
.facts {
  display: grid;
  grid-template-columns: max-content 1fr;
  gap: 6px 16px;
  margin: 0;
  font-size: 0.875rem;
}
.facts dt {
  color: #bdbdbd;
}
.facts dd {
  margin: 0;
  overflow-wrap: anywhere;
}
.message,
.json {
  margin: 0;
  padding: 10px 12px;
  border-radius: 8px;
  background: rgba(0, 0, 0, 0.25);
  border: 1px solid rgba(255, 255, 255, 0.1);
  font-size: 0.8rem;
  white-space: pre-wrap;
  overflow-wrap: anywhere;
  max-height: 320px;
  overflow: auto;
}
.message.error {
  color: #ff8a80;
  border-color: rgba(244, 67, 54, 0.4);
  background: rgba(244, 67, 54, 0.08);
}
.chain-row {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
  align-items: baseline;
  font-size: 0.875rem;
  margin-bottom: 8px;
}
.chain-list {
  list-style: none;
  padding: 0;
  margin: 0;
  display: grid;
  gap: 6px;
  font-size: 0.875rem;
}
.chain-list li {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  align-items: baseline;
}
.child-status {
  margin-left: auto;
  font-size: 0.8rem;
  font-weight: 600;
}
.link {
  background: none;
  border: 0;
  padding: 0;
  color: #64b5f6;
  font: inherit;
  font-weight: 600;
  cursor: pointer;
  text-decoration: underline;
  text-underline-offset: 2px;
}
.link:focus-visible {
  outline: 2px solid #64b5f6;
  outline-offset: 2px;
}
</style>
