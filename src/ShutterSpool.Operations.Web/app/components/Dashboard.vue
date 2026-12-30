<script setup lang="ts">
import type { DashboardSnapshot } from '~/api/models/index'

const props = defineProps<{
  data: DashboardSnapshot
  busy: boolean
  problem: string
  outcome: string
}>()
const emit = defineEmits<{
  refresh: []
  logout: []
  provision: [subject: string, confirmed: boolean]
}>()

const subject = ref('')
const confirmed = ref(false)

function provision() {
  if (props.busy || !confirmed.value) return
  emit('provision', subject.value, confirmed.value)
  confirmed.value = false
}

function size(bytes?: number | null) {
  if (bytes == null) return 'Unknown'
  if (bytes < 2 ** 20) return `${bytes.toLocaleString()} B`
  const gib = bytes >= 2 ** 30
  const value = bytes / (gib ? 2 ** 30 : 2 ** 20)
  return `${value.toLocaleString(undefined, { maximumFractionDigits: 2 })} ${gib ? 'GiB' : 'MiB'}`
}

function sampleAge(observed?: Date | null) {
  const checked = props.data.checkedAt
  if (!checked || !observed || observed > checked) return 'No storage sample'
  const seconds = Math.round((checked.getTime() - observed.getTime()) / 1000)
  return `Sampled ${seconds.toLocaleString()}s ago`
}

const settings = computed(() => {
  const values = props.data.settings
  return {
    'Camera host': values?.cameraHost,
    'Participant issuer': values?.participantIssuer,
    'Operator issuer': values?.operatorIssuer,
    'Spool reserve': size(values?.reservedBytes),
    'Preview prewarming': values?.prewarmMode,
    'Concurrent previews': values?.concurrentPreviews,
    'Background previews': values?.backgroundPreviews,
    'Shutdown timeout (s)': values?.shutdownTimeout,
  }
})

const counts = {
  accepted: 'Accepted',
  delivered: 'Delivered',
  queued: 'In queue',
  failures: 'Issues',
}
const rows = computed(() => [...props.data.workspaces ?? []].sort((a, b) =>
  Number(!!b.metrics?.failures) - Number(!!a.metrics?.failures)))
const ready = computed(() => rows.value.filter(row => row.ready))
const complete = computed(() => ready.value.every(row => row.metrics))
const allocated = computed(() => rows.value.reduce((sum, row) => sum + (row.allocatedBytes ?? 0), 0))

function total(field: 'queued' | 'failures') {
  if (!complete.value) return 'Unknown'
  return ready.value.reduce((sum, row) => sum + (row.metrics?.[field] ?? 0), 0).toLocaleString()
}
</script>

<template>
  <header class="app-header">
    <strong class="brand"><img src="/shutter-color.png" width="40" height="40" alt="">ShutterSpool</strong>
    <a class="settings-link" href="#instance" aria-label="Instance settings">
      <UIcon name="i-lucide-settings" aria-hidden="true" />
      <span>Instance settings</span>
    </a>
    <UButton color="neutral" variant="ghost" icon="i-lucide-log-out" @click="emit('logout')">Sign out</UButton>
  </header>

  <main>
    <div class="toolbar">
      <h1>Operations</h1>
      <span class="readiness" :class="data.serverReady ? 'healthy' : 'warning'">
        <UIcon :name="data.serverReady ? 'i-lucide-circle-check' : 'i-lucide-triangle-alert'" aria-hidden="true" />
        {{ data.serverReady ? 'Server ready' : 'Server not ready or unreachable' }}
      </span>
      <time v-if="data.checkedAt" :datetime="data.checkedAt.toISOString()">
        Checked {{ data.checkedAt.toUTCString().slice(5, 25) }} UTC
      </time>
      <UButton color="neutral" variant="outline" icon="i-lucide-refresh-cw" :disabled="busy" @click="emit('refresh')">
        {{ busy ? 'Working…' : 'Refresh' }}
      </UButton>
    </div>

    <div class="overview">
      <p v-if="!data.workspaces" class="problem" role="alert">
        Registry unavailable. Check the control database and refresh to retry.
      </p>
      <template v-else>
        <dl class="totals" aria-label="Instance totals">
          <div>
            <dt>Allocated capacity</dt>
            <dd>{{ size(allocated) }} <small>of {{ size(data.budget) }}</small></dd>
            <progress v-if="data.budget && data.budget > 0" :value="allocated" :max="data.budget" aria-label="Allocated bytes" />
          </div>
          <div><dt>Provisioned workspaces</dt><dd>{{ ready.length }} <small>of {{ rows.length }}</small></dd></div>
          <div><dt>In queue</dt><dd>{{ total('queued') }}</dd></div>
          <div><dt>Delivery issues</dt><dd :class="{ warning: complete && rows.some(row => row.metrics?.failures) }">{{ total('failures') }}</dd></div>
        </dl>

        <section>
          <h2>Workspaces</h2>
          <p v-if="!rows.length">No registered workspaces yet.</p>
          <p v-if="!complete" class="warning" role="alert">Some workspace databases are unavailable. Queue and issue totals are unknown.</p>
          <template v-if="rows.length">
            <div class="ledger">
              <div class="columns labels" aria-hidden="true">
                <span>Workspace</span><span>Used / quota</span>
                <span v-for="label in counts" :key="label">{{ label }}</span>
              </div>
              <article v-for="row in rows" :key="row.name ?? ''" class="columns">
                <div>
                  <h3>{{ row.name }}</h3>
                  <span :class="row.metrics ? 'healthy' : 'warning'">
                    {{ !row.ready ? 'Provisioning incomplete' : row.metrics ? 'Provisioned' : 'Metrics unavailable' }}
                  </span>
                  <small>{{ size(row.allocatedBytes) }} allocated</small>
                </div>
                <template v-if="row.metrics">
                  <div>
                    <span class="field-label">Used / quota</span>
                    {{ size(row.metrics.usedBytes) }} / {{ size(row.metrics.quotaBytes) }}
                    <progress v-if="row.metrics.usedBytes != null && row.metrics.quotaBytes && row.metrics.quotaBytes > 0"
                      :value="row.metrics.usedBytes" :max="row.metrics.quotaBytes" aria-label="Quota used" />
                    <small>{{ sampleAge(row.metrics.observedAt) }}</small>
                  </div>
                  <div v-for="(label, field) in counts" :key="field" :class="{ warning: field === 'failures' && row.metrics.failures }">
                    <span class="field-label">{{ label }}</span>
                    {{ row.metrics[field]?.toLocaleString() ?? 'Unknown' }}
                  </div>
                </template>
              </article>
            </div>
            <p class="note">Accepted counts originals. Issues include failed and ambiguous deliveries. Storage readings older than one minute appear as unknown.</p>
          </template>
        </section>
      </template>

      <section v-if="data.workspaces || problem || outcome" id="setup" tabindex="-1">
        <h2>First Owner setup</h2>
        <p v-if="outcome" role="status" class="outcome">{{ outcome }}</p>
        <p v-if="problem" role="alert" class="problem">{{ problem }}</p>
        <template v-if="data.workspaces">
          <form v-if="data.window" @submit.prevent="provision">
            <h3>{{ data.window.name }} · {{ size(data.window.allocation) }}</h3>
            <p id="format">Verify the participant in {{ data.window.issuer }}. Copy the full lowercase UUID from Keycloak, including hyphens.</p>
            <label for="subject">Participant user ID</label>
            <textarea id="subject" v-model="subject" name="subject" required autocomplete="off" rows="2" maxlength="64"
              spellcheck="false" aria-describedby="format" :disabled="busy" @input="confirmed = false" />
            <blockquote v-if="data.window.terms">{{ data.window.terms }}</blockquote>
            <label class="confirmation">
              <input v-model="confirmed" type="checkbox" required :disabled="busy">
              I verified this participant and recorded their consent to ownership, including trial assent for a trial workspace.
            </label>
            <UButton type="submit" :disabled="busy" class="primary">
              Provision {{ data.window.name }} and grant ownership
            </UButton>
          </form>
          <template v-else>
            <p v-for="slot in data.slots" :key="slot.name ?? ''"><strong>{{ slot.name }}</strong> · {{ size(slot.allocation) }} configured</p>
            <p>No provisioning window available. Stop writers, open a window for a prepared slot on the host, then refresh.</p>
          </template>
        </template>
      </section>
    </div>

    <section id="instance" tabindex="-1">
      <h2>Instance settings</h2>
      <p class="note">Shared package configuration. Service-specific overrides are excluded.</p>
      <dl>
        <div v-for="(value, label) in settings" :key="label">
          <dt>{{ label }}</dt>
          <dd>{{ value ?? 'Default' }}</dd>
        </div>
      </dl>
    </section>
  </main>
</template>
