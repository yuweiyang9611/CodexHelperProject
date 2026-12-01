import { defineStore } from 'pinia'
import { computed, ref, watch } from 'vue'
import { host } from '../host'
import { preferredRuntime, writePreference } from '../preferences'
import { HOST_CAPABILITY, type HostCapabilityName } from '../hostCapabilities'
import type { AgentRuntime, AppSettings, CombinedSnapshots, DashboardSnapshot, InitializeResult, LocalOperationResult, RateCatalogSnapshot, StatusStripControlState, UpdateCheckResult, UpdateState } from '../types'

export const useDashboardStore = defineStore('dashboard', () => {
  const snapshot = ref<DashboardSnapshot | null>(null)
  const isLoading = ref(true)
  const isRefreshing = ref(false)
  const error = ref<string | null>(null)
  // Whether `error` came from reading Codex or Claude usage. The Antigravity view hides
  // those (they do not describe its page) but must still show failed saves and updates.
  // Every write to `error` resets it; only setUsageError marks one.
  const errorFromUsage = ref(false)
  let writingUsageError = false
  watch(error, () => { errorFromUsage.value = writingUsageError }, { flush: 'sync' })
  function setUsageError(message: string) {
    writingUsageError = true
    try { error.value = message } finally { writingUsageError = false }
  }
  const settings = ref<AppSettings | null>(null)
  const settingsDraft = ref<AppSettings | null>(null)

  const updateStatus = ref<UpdateCheckResult | null>(null)
  const updateState = ref<UpdateState | null>(null)
  const isInstallingUpdate = ref(false)
  const rateCatalog = ref<RateCatalogSnapshot | null>(null)
  const isCheckingUpdates = ref(false)
  const isRunningLocalOperation = ref(false)
  const isUpdatingSettings = ref(false)
  const operationStatus = ref<string | null>(null)
  const statusStripState = ref<StatusStripControlState | null>(null)
  const desktopState = ref<{ attached: boolean; message: string } | null>(null)
  const isControllingStatusStrip = ref(false)
  const appVersion = ref('development')
  const hostPlatform = ref('unknown')
  const hostIsPackaged = ref(false)
  const hostCapabilities = ref<string[]>([])
  const combined = ref<CombinedSnapshots | null>(null)
  const isLoadingCombined = ref(false)
  const combinedError = ref<string | null>(null)
  let listenersBound = false
  let snapshotOperationGeneration = 0
  // Declared alongside the snapshot generation, not at module scope: the store's setup
  // function re-runs per Pinia instance, and a counter that outlived it would let a
  // promise leaked from one test satisfy the latest-generation check in the next.
  // Deliberately separate from snapshotOperationGeneration — a combined load must not
  // cancel a pending runtime switch, nor be cancelled by one.
  let combinedGeneration = 0
  let pendingRuntime: AgentRuntime | null = null

  const runtime = computed(() => snapshot.value?.runtime ?? 'codex')
  const compactMode = computed(() => settings.value?.compactMode ?? false)
  const settingsDirty = computed(() => JSON.stringify(settingsDraft.value) !== JSON.stringify(settings.value))

  function hasHostCapability(capability: HostCapabilityName): boolean {
    return hostCapabilities.value.includes(capability)
  }

  function unavailableStatusStripState(currentSettings: AppSettings | null = settings.value): StatusStripControlState {
    return {
      configuredEnabled: currentSettings?.statusStripEnabled ?? false,
      visible: false,
      positionLocked: currentSettings?.statusStripPositionLocked ?? false,
      hasManualPosition: false,
      positionMode: '当前不可用',
      displayName: '当前宿主',
      message: '当前宿主尚未接入顶部状态条；已保存设置会保留，但暂不生效。',
    }
  }

  function cloneSettings(value: AppSettings): AppSettings {
    return {
      ...value,
      customModelRates: (value.customModelRates ?? []).map((rate) => ({ ...rate })),
    }
  }

  function copySettings(value: AppSettings): AppSettings {
    const copied = cloneSettings(value)
    return {
      ...copied,
      autoInstallUpdates: copied.autoInstallUpdates ?? true,
      isRateCatalogPinned: copied.isRateCatalogPinned ?? false,
      customModelRates: copied.customModelRates.map((rate) => ({
        ...rate,
        effectiveFrom: rate.effectiveFrom || null,
        matchMode: rate.matchMode ?? 'exact',
      })),
    }
  }

  function errorMessage(reason: unknown): string {
    return reason instanceof Error ? reason.message : String(reason)
  }

  function beginSnapshotOperation(): number {
    snapshotOperationGeneration += 1
    return snapshotOperationGeneration
  }

  function isLatestSnapshotOperation(generation: number): boolean {
    return generation === snapshotOperationGeneration
  }

  function applyHostSettings(changed: AppSettings) {
    const previous = settings.value
    const draft = settingsDraft.value
    if (!previous || !draft || !settingsDirty.value) {
      settings.value = copySettings(changed)
      settingsDraft.value = copySettings(changed)
      return
    }

    const merged = { ...changed } as Record<string, unknown>
    const previousValues = previous as unknown as Record<string, unknown>
    const draftValues = draft as unknown as Record<string, unknown>
    for (const key of Object.keys(draftValues)) {
      if (JSON.stringify(draftValues[key]) !== JSON.stringify(previousValues[key])) {
        merged[key] = draftValues[key]
      }
    }

    settings.value = copySettings(changed)
    settingsDraft.value = copySettings(merged as unknown as AppSettings)
  }

  function applySavedSettings(changed: AppSettings, submittedDraft: AppSettings) {
    const currentDraft = settingsDraft.value
    const merged = { ...changed } as Record<string, unknown>
    if (currentDraft) {
      const currentValues = currentDraft as unknown as Record<string, unknown>
      const submittedValues = submittedDraft as unknown as Record<string, unknown>
      for (const key of Object.keys(currentValues)) {
        if (JSON.stringify(currentValues[key]) !== JSON.stringify(submittedValues[key])) {
          merged[key] = currentValues[key]
        }
      }
    }

    settings.value = copySettings(changed)
    settingsDraft.value = copySettings(merged as unknown as AppSettings)
  }

  async function initialize() {
    isLoading.value = true
    error.value = null
    hostPlatform.value = 'unknown'
    hostIsPackaged.value = false
    hostCapabilities.value = []
    updateState.value = null
    if (!listenersBound) {
      listenersBound = true
      host.on('update.stateChanged', payload => { updateState.value = payload as UpdateState })
      host.on('update.checked', payload => { updateStatus.value = payload as UpdateCheckResult })
      host.on('usage.snapshotChanged', (payload) => {
        const changed = payload as DashboardSnapshot
        if (pendingRuntime !== null && changed.runtime !== pendingRuntime) return
        snapshotOperationGeneration += 1
        if (pendingRuntime !== null) writePreference('runtime', changed.runtime)
        pendingRuntime = null
        snapshot.value = changed
        isRefreshing.value = false
      })
      host.on('usage.refreshStarted', () => { isRefreshing.value = true })
      host.on('usage.refreshFailed', (payload) => {
        if (pendingRuntime !== null) return
        snapshotOperationGeneration += 1
        setUsageError((payload as { message?: string })?.message ?? '刷新失败')
        isRefreshing.value = false
      })
      host.on('settings.changed', (payload) => {
        applyHostSettings(payload as AppSettings)
        // Rates, workspace and subagent settings change both runtimes' figures.
        // A save already emits this event. Invalidating in saveSettings too would
        // issue two combined reads for one save.
        if (isLoadingCombined.value) combinedGeneration++
        else if (combined.value) void loadCombined(true)
      })
      host.on('statusStrip.stateChanged', (payload) => {
        if (!hasHostCapability(HOST_CAPABILITY.statusStripControl)) return
        statusStripState.value = payload as StatusStripControlState
      })
      host.on('desktop.stateChanged', (payload) => {
        desktopState.value = payload as { attached: boolean; message: string }
      })
      host.on('window.compactChanged', (payload) => {
        const enabled = Boolean((payload as { enabled?: boolean })?.enabled)
        if (settings.value) settings.value.compactMode = enabled
        if (settingsDraft.value) settingsDraft.value.compactMode = enabled
      })
    }

    const failures: string[] = []
    try {
      const initialized = await host.request<InitializeResult>('app.initialize')
      appVersion.value = initialized.appVersion
      hostPlatform.value = initialized.platform
      hostIsPackaged.value = initialized.isPackaged
      hostCapabilities.value = Array.isArray(initialized.capabilities)
        ? [...new Set(initialized.capabilities.filter((capability) => typeof capability === 'string'))]
        : []
    } catch (reason) {
      failures.push(`宿主初始化失败：${errorMessage(reason)}`)
    }

    const snapshotGeneration = beginSnapshotOperation()
    if (hasHostCapability(HOST_CAPABILITY.automaticUpdates)) {
      try { updateState.value = await host.request<UpdateState>('update.state') }
      catch (reason) { failures.push(`更新状态读取失败：${errorMessage(reason)}`) }
    }
    const statusStripSupported = hasHostCapability(HOST_CAPABILITY.statusStripControl)
    const [snapshotResult, settingsResult, rateCatalogResult, statusStripResult] = await Promise.allSettled([
      host.request<DashboardSnapshot>('usage.getSnapshot'),
      host.request<AppSettings>('settings.get'),
      host.request<RateCatalogSnapshot>('rates.getCatalog'),
      statusStripSupported
        ? host.request<StatusStripControlState>('statusStrip.getState')
        : Promise.resolve<StatusStripControlState | null>(null),
    ])
    if (isLatestSnapshotOperation(snapshotGeneration)) {
      if (snapshotResult.status === 'fulfilled') snapshot.value = snapshotResult.value
      else failures.push(`用量读取失败：${errorMessage(snapshotResult.reason)}`)
    }
    if (settingsResult.status === 'fulfilled') {
      settings.value = copySettings(settingsResult.value)
      settingsDraft.value = copySettings(settingsResult.value)
      if (settingsResult.value.checkForUpdates) void checkForUpdates(false)
    } else {
      failures.push(`设置读取失败：${errorMessage(settingsResult.reason)}`)
    }
    if (rateCatalogResult.status === 'fulfilled') rateCatalog.value = rateCatalogResult.value
    else failures.push(`费率目录读取失败：${errorMessage(rateCatalogResult.reason)}`)
    if (!statusStripSupported) {
      statusStripState.value = unavailableStatusStripState(settings.value)
    } else if (statusStripResult.status === 'fulfilled' && statusStripResult.value) {
      statusStripState.value = statusStripResult.value
    } else if (statusStripResult.status === 'rejected') {
      failures.push(`状态条状态读取失败：${errorMessage(statusStripResult.reason)}`)
    }

    const remembered = preferredRuntime()
    if (remembered && snapshot.value && remembered !== runtime.value) await selectRuntime(remembered)
    error.value = failures.length ? failures.join('；') : error.value
    isLoading.value = false
  }

  async function saveSettings() {
    if (isInstallingUpdate.value) return
    if (!settingsDraft.value || isUpdatingSettings.value || isRunningLocalOperation.value) return
    if (!settings.value) return
    isUpdatingSettings.value = true
    error.value = null
    try {
      const baseline = copySettings(settings.value)
      const submittedDraft = cloneSettings(settingsDraft.value)
      const draft = copySettings(submittedDraft)
      const patch: Partial<AppSettings> = {}
      const patchValues = patch as Record<string, unknown>
      const baselineValues = baseline as unknown as Record<string, unknown>
      const draftValues = draft as unknown as Record<string, unknown>
      for (const key of Object.keys(draftValues)) {
        if (JSON.stringify(draftValues[key]) !== JSON.stringify(baselineValues[key])) {
          patchValues[key] = draftValues[key]
        }
      }

      const saved = await host.request<AppSettings>('settings.update', { patch })
      applySavedSettings(saved, submittedDraft)
      await refreshStatusStripState()
      await refresh()
    } catch (reason) {
      error.value = errorMessage(reason)
      // Startup registration is a native transaction. If Windows rejects it,
      // keep the rest of the user's draft but put this switch back on the last
      // state the backend actually committed.
      if (settings.value && settingsDraft.value) {
        settingsDraft.value.startAtLogin = settings.value.startAtLogin
      }
    } finally {
      isUpdatingSettings.value = false
    }
  }

  function resetSettingsDraft() {
    if (settings.value) settingsDraft.value = copySettings(settings.value)
  }

  async function refreshStatusStripState() {
    if (!hasHostCapability(HOST_CAPABILITY.statusStripControl)) {
      statusStripState.value = unavailableStatusStripState()
      return
    }
    try {
      statusStripState.value = await host.request<StatusStripControlState>('statusStrip.getState')
    } catch (reason) {
      statusStripState.value = {
        configuredEnabled: settings.value?.statusStripEnabled ?? false,
        visible: false,
        positionLocked: settings.value?.statusStripPositionLocked ?? false,
        hasManualPosition: false,
        positionMode: '状态未知',
        displayName: '状态未知',
        message: errorMessage(reason),
      }
    }
  }

  async function previewStatusStrip() {
    if (!hasHostCapability(HOST_CAPABILITY.statusStripControl)
      || !settingsDraft.value || isControllingStatusStrip.value || isUpdatingSettings.value) return
    isControllingStatusStrip.value = true
    try {
      const patch: Partial<AppSettings> = {
        statusStripQuotaMode: settingsDraft.value.statusStripQuotaMode,
        statusStripShowTodayTokens: settingsDraft.value.statusStripShowTodayTokens,
        statusStripPositionLocked: settingsDraft.value.statusStripPositionLocked,
      }
      statusStripState.value = await host.request<StatusStripControlState>('statusStrip.preview', { patch })
    } catch (reason) {
      error.value = errorMessage(reason)
    } finally {
      isControllingStatusStrip.value = false
    }
  }

  async function recoverStatusStrip() {
    if (!hasHostCapability(HOST_CAPABILITY.statusStripControl)
      || isControllingStatusStrip.value || isUpdatingSettings.value) return
    isControllingStatusStrip.value = true
    try {
      statusStripState.value = await host.request<StatusStripControlState>('statusStrip.recover')
    } catch (reason) {
      error.value = errorMessage(reason)
    } finally {
      isControllingStatusStrip.value = false
    }
  }

  async function toggleCompact() {
    if (isRunningLocalOperation.value || isUpdatingSettings.value) return
    isUpdatingSettings.value = true
    error.value = null
    try {
      const result = await host.request<{ enabled: boolean }>('window.toggleCompact')
      if (settings.value) settings.value.compactMode = result.enabled
      if (settingsDraft.value) settingsDraft.value.compactMode = result.enabled
    } catch (reason) {
      error.value = errorMessage(reason)
    } finally {
      isUpdatingSettings.value = false
    }
  }

  /**
   * Loads both runtimes for the combined view.
   *
   * Lazy and cached: the two reads are expensive, so a tab switch back to a view that
   * already has data must not pay for them again. Failures land in `combinedError`
   * alone — a combined read that fails is no reason to take over the dashboard's error
   * banner for data the user can still see.
   */
  async function loadCombined(force = false) {
    if (combined.value && !force) return
    if (isLoadingCombined.value) return
    isLoadingCombined.value = true
    combinedError.value = null
    try {
      while (true) {
        const revision = combinedGeneration
        try {
          const result = await host.request<CombinedSnapshots>('usage.getCombined')
          if (revision !== combinedGeneration) continue
          combined.value = result
        } catch (reason) {
          if (revision !== combinedGeneration) continue
          combinedError.value = errorMessage(reason)
        }
        return
      }
    } finally {
      isLoadingCombined.value = false
    }
  }

  async function checkForUpdates(force = true) {
    if (isCheckingUpdates.value) return
    isCheckingUpdates.value = true
    try {
      updateStatus.value = await host.request<UpdateCheckResult>('update.check', { force })
    } catch (reason) {
      updateStatus.value = {
        currentVersion: 'unknown', isUpdateAvailable: false, isPrerelease: false,
        checkedAt: new Date().toISOString(), status: errorMessage(reason),
      }
    } finally {
      isCheckingUpdates.value = false
    }
  }

  async function downloadUpdate() {
    try {
      await checkForUpdates(true)
      if (updateStatus.value?.isUpdateAvailable) await host.request('update.download')
    }
    catch (reason) { error.value = errorMessage(reason) }
  }

  async function installUpdate() {
    if (isInstallingUpdate.value || isRunningLocalOperation.value || isUpdatingSettings.value) return
    isInstallingUpdate.value = true
    try { await host.request('update.install') }
    catch (reason) { error.value = errorMessage(reason); isInstallingUpdate.value = false }
  }

  async function openReleasePage() {
    try {
      await host.request('update.openRelease')
    } catch (reason) {
      error.value = errorMessage(reason)
    }
  }

  async function runLocalOperation(method: string, payload: object = {}) {
    if (isInstallingUpdate.value) return false
    if (isRunningLocalOperation.value || isUpdatingSettings.value) return false
    isRunningLocalOperation.value = true
    operationStatus.value = null
    try {
      const result = await host.request<LocalOperationResult>(method, payload)
      operationStatus.value = result.message
      if (result.settings) applyHostSettings(result.settings)
      if (method === 'data.clearHistory' && result.success) {
        const hadCombined = combined.value !== null
        combined.value = null
        combinedGeneration++
        if (hadCombined && !isLoadingCombined.value) void loadCombined()
      }
      return result.success
    } catch (reason) {
      operationStatus.value = errorMessage(reason)
      return false
    } finally {
      isRunningLocalOperation.value = false
    }
  }

  async function refresh() {
    if (isRefreshing.value) return
    const generation = beginSnapshotOperation()
    isRefreshing.value = true
    error.value = null
    try {
      const refreshed = await host.request<DashboardSnapshot>('usage.refresh')
      if (isLatestSnapshotOperation(generation)) snapshot.value = refreshed
    } catch (reason) {
      if (isLatestSnapshotOperation(generation)) setUsageError(errorMessage(reason))
    } finally {
      if (isLatestSnapshotOperation(generation)) isRefreshing.value = false
    }
  }

  async function selectRuntime(nextRuntime: AgentRuntime) {
    if (nextRuntime === runtime.value && pendingRuntime === null) return
    const generation = beginSnapshotOperation()
    pendingRuntime = nextRuntime
    isRefreshing.value = true
    error.value = null
    try {
      const selected = await host.request<DashboardSnapshot>('runtime.select', { runtime: nextRuntime })
      if (isLatestSnapshotOperation(generation)) {
        snapshot.value = selected
        writePreference('runtime', selected.runtime)
      }
    } catch (reason) {
      if (isLatestSnapshotOperation(generation)) setUsageError(errorMessage(reason))
    } finally {
      if (isLatestSnapshotOperation(generation)) {
        pendingRuntime = null
        isRefreshing.value = false
      }
    }
  }

  return {
    updateState, isInstallingUpdate, downloadUpdate, installUpdate,
    desktopState,
    snapshot, settings, settingsDraft, settingsDirty, updateStatus, rateCatalog, isCheckingUpdates, isRunningLocalOperation, isUpdatingSettings, operationStatus, statusStripState, isControllingStatusStrip, appVersion,
    hostPlatform, hostIsPackaged, hostCapabilities, hasHostCapability,
    isLoading, isRefreshing, error, errorFromUsage, runtime, compactMode,
    combined, isLoadingCombined, combinedError, loadCombined,
    initialize, refresh, selectRuntime, saveSettings, resetSettingsDraft, toggleCompact, previewStatusStrip, recoverStatusStrip, refreshStatusStripState,
    checkForUpdates, openReleasePage, runLocalOperation,
  }
})
