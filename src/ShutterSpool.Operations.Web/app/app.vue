<script setup lang="ts">
import { DefaultRequestAdapter } from '@microsoft/kiota-bundle'
import { HttpClient } from '@microsoft/kiota-http-fetchlibrary'
import { createOperationsClient } from './api/operationsClient'
import type { DashboardSnapshot } from './api/models/index'

const data = shallowRef<DashboardSnapshot>()
const busy = ref(false)
const problem = ref('')
const outcome = ref('')
const csrf = document.querySelector<HTMLMetaElement>('meta[name="csrf-token"]')!.content
const logout = ref<HTMLFormElement>()

// Never retry a maintenance command or follow an expired session into Keycloak via fetch.
const http = new HttpClient(undefined, {
  next: undefined,
  execute: (url, init) => fetch(url, { ...init, mode: 'same-origin', redirect: 'error' }),
})
const adapter = new DefaultRequestAdapter({
  authenticateRequest: request => {
    request.headers.add('RequestVerificationToken', csrf)
    return Promise.resolve()
  },
}, undefined, undefined, http)
adapter.baseUrl = location.origin
const api = createOperationsClient(adapter)

async function refresh() {
  busy.value = true
  try {
    const snapshot = await api.dashboard.get()
    if (!snapshot?.checkedAt) throw new Error('Missing dashboard timestamp')
    // Kiota can deserialize a JSON null object as an empty model.
    if (!snapshot.window?.id) snapshot.window = null
    for (const row of snapshot.workspaces ?? []) {
      if (row.metrics?.accepted == null) row.metrics = null
    }
    data.value = snapshot
    problem.value = ''
  } catch {
    data.value = undefined
    problem.value = 'Could not load operations. Reload to check your session and try again.'
  } finally {
    busy.value = false
  }
}

async function provision(subject: string, confirmed: boolean) {
  const window = data.value?.window?.id
  if (!window || busy.value) return
  busy.value = true
  outcome.value = problem.value = ''
  try {
    const result = await api.provision.post({ window, subject, confirmed })
    if (result?.problem) problem.value = result.problem
    else if (result?.outcome) {
      outcome.value = result.outcome
      await refresh()
    } else throw new Error('Missing provisioning result')
  } catch {
    problem.value = 'No confirmed result. Check the registry and setup audit before retrying with the same Owner.'
  } finally {
    busy.value = false
    await nextTick()
    document.getElementById('setup')?.focus()
  }
}

onMounted(refresh)
</script>

<template>
  <UApp>
    <Dashboard v-if="data" :key="String(data.window?.id)" :data="data" :busy="busy"
      :problem="problem" :outcome="outcome" @refresh="refresh" @logout="logout?.submit()" @provision="provision" />
    <main v-else>
      <h1>Operations</h1>
      <UButton color="neutral" variant="ghost" @click="logout?.submit()">Sign out</UButton>
      <output v-if="outcome">{{ outcome }}</output>
      <output v-if="busy">Loading operations…</output>
      <template v-else>
        <p role="alert">{{ problem }}</p>
        <a href="/">Reload operations</a>
      </template>
    </main>
    <form ref="logout" method="post" action="/logout" hidden>
      <input type="hidden" name="__RequestVerificationToken" :value="csrf">
    </form>
  </UApp>
</template>
