import { createPinia, setActivePinia } from 'pinia'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { DEMO_HOST_CAPABILITIES, HOST_CAPABILITY } from '../../src/hostCapabilities'
import type { AppSettings, DashboardSnapshot } from '../../src/types'
import { appSettings, runtimeRead, snapshot } from './fixtures'

const mocks = vi.hoisted(() => ({
  request: vi.fn<(method: string, payload?: object) => Promise<unknown>>(),
  listeners: new Map<string, (payload: unknown) => void>(),
}))

vi.mock('../../src/host', () => ({
  host: {
    request: (method: string, payload?: object) => mocks.request(method, payload),
    on: (event: string, handler: (payload: unknown) => void) => {
      mocks.listeners.set(event, handler)
    },
  },
}))

const { useDashboardStore } = await import('../../src/stores/dashboard')

/** A promise whose settlement this test controls. */
function deferred<T>() {
  let resolve!: (value: T) => void
  let reject!: (reason: unknown) => void
  const promise = new Promise<T>((res, rej) => {
    resolve = res
    reject = rej
  })
  return { promise, resolve, reject }
}

/** Route each IPC method to a canned result, defaulting to a benign value. */
function routeRequests(routes: Record<string, unknown | (() => unknown)>) {
  mocks.request.mockImplementation(async (method) => {
    if (method in routes) {
      const route = routes[method]
      return typeof route === 'function' ? (route as () => unknown)() : route
    }
    if (method === 'app.initialize') return { appVersion: '9.9.9', platform: 'test', theme: 'dark', isPackaged: false, capabilities: [...DEMO_HOST_CAPABILITIES] }
    if (method === 'settings.get') return appSettings()
    if (method === 'rates.getCatalog') return { builtIn: {}, builtInRates: [] }
    if (method === 'statusStrip.getState') return {
      configuredEnabled: false,
      visible: false,
      positionLocked: false,
      hasManualPosition: false,
      positionMode: '跟随 Codex',
      displayName: '主显示器 · DISPLAY1',
      message: '状态条当前已关闭。',
    }
    return snapshot()
  })
}

function emit(event: string, payload: unknown) {
  const handler = mocks.listeners.get(event)
  if (!handler) throw new Error(`no listener bound for ${event}`)
  handler(payload)
}

beforeEach(() => {
  localStorage.clear()
  setActivePinia(createPinia())
  mocks.request.mockReset()
  mocks.listeners.clear()
})

describe('runtime preference', () => {
  it('restores the last successfully selected runtime when initialized', async () => {
    localStorage.setItem('codexu.runtime', 'claudeCode')
    routeRequests({ 'usage.getSnapshot': snapshot({ runtime: 'codex' }), 'runtime.select': snapshot({ runtime: 'claudeCode' }) })
    const store = useDashboardStore()
    await store.initialize()
    expect(store.runtime).toBe('claudeCode')
    expect(mocks.request).toHaveBeenCalledWith('runtime.select', { runtime: 'claudeCode' })
  })
  it('persists event-confirmed switches and ignores invalid saved values', async () => {
    localStorage.setItem('codexu.runtime', 'other-runtime')
    routeRequests({})
    const store = useDashboardStore()
    await store.initialize()
    expect(mocks.request.mock.calls.some(([method]) => method === 'runtime.select')).toBe(false)
    const runtimeSwitch = deferred<DashboardSnapshot>()
    mocks.request.mockImplementation(async method => method === 'runtime.select' ? runtimeSwitch.promise : snapshot())
    const pending = store.selectRuntime('claudeCode')
    emit('usage.snapshotChanged', snapshot({ runtime: 'claudeCode' }))
    runtimeSwitch.resolve(snapshot({ runtime: 'claudeCode' })); await pending
    expect(localStorage.getItem('codexu.runtime')).toBe('claudeCode')
  })
})

describe('automatic updates', () => {
  it('hydrates native update state and follows background progress events', async () => {
    routeRequests({
      'app.initialize': { appVersion: '0.6.0', platform: 'windows', isPackaged: true, capabilities: [HOST_CAPABILITY.automaticUpdates] },
      'settings.get': appSettings({ checkForUpdates: false }),
      'update.state': { supported: true, phase: 'downloading', progress: 34, message: '正在下载' },
    })
    const store = useDashboardStore()
    await store.initialize()
    expect(store.updateState?.progress).toBe(34)
    emit('update.stateChanged', { supported: true, phase: 'ready', version: '0.7.0', message: '已就绪' })
    expect(store.updateState?.phase).toBe('ready')
    emit('update.checked', { currentVersion: '0.6.0', latestVersion: '0.7.0', isUpdateAvailable: true })
    expect(store.updateStatus?.latestVersion).toBe('0.7.0')
    await store.installUpdate()
    await store.installUpdate()
    expect(mocks.request.mock.calls.filter(([method]) => method === 'update.install')).toHaveLength(1)
  })

  it('does not issue updater methods to legacy hosts', async () => {
    routeRequests({ 'settings.get': appSettings({ checkForUpdates: false }) })
    const store = useDashboardStore()
    await store.initialize()
    expect(store.updateState).toBeNull()
    expect(mocks.request.mock.calls.some(([method]) => method === 'update.state')).toBe(false)
  })

  it('keeps the app usable when native restart fails and defers during maintenance', async () => {
    routeRequests({ 'update.install': () => { throw new Error('未下载完成') } })
    const store = useDashboardStore()
    store.isRunningLocalOperation = true
    await store.installUpdate()
    expect(mocks.request).not.toHaveBeenCalled()
    store.isRunningLocalOperation = false
    await store.installUpdate()
    expect(store.isInstallingUpdate).toBe(false)
    expect(store.error).toBe('未下载完成')
  })
})

describe('initialize', () => {
  it('loads every source and reports no error on success', async () => {
    const loaded = snapshot({ refreshedAt: '2026-07-14T00:00:00Z' })
    routeRequests({
      'usage.getSnapshot': loaded,
      'settings.get': appSettings({ checkForUpdates: false }),
    })

    const store = useDashboardStore()
    await store.initialize()

    expect(store.error).toBeNull()
    expect(store.isLoading).toBe(false)
    expect(store.snapshot).toEqual(loaded)
    expect(mocks.request.mock.calls.some(([method]) => method.startsWith('todos.'))).toBe(false)
    expect(store.appVersion).toBe('9.9.9')
    expect(store.hostPlatform).toBe('test')
    expect(store.hostIsPackaged).toBe(false)
    expect(store.hasHostCapability(HOST_CAPABILITY.statusStripControl)).toBe(true)
  })

  it('replaces and de-duplicates host capabilities on every handshake', async () => {
    let capabilities: string[] = [HOST_CAPABILITY.tray, HOST_CAPABILITY.tray, HOST_CAPABILITY.globalHotKey]
    routeRequests({
      'app.initialize': () => ({
        appVersion: '1', platform: 'windows', theme: 'dark', isPackaged: true, capabilities,
      }),
      'settings.get': appSettings({ checkForUpdates: false }),
    })
    const store = useDashboardStore()

    await store.initialize()
    expect(store.hostCapabilities).toEqual([HOST_CAPABILITY.tray, HOST_CAPABILITY.globalHotKey])
    expect(store.hostIsPackaged).toBe(true)

    capabilities = [HOST_CAPABILITY.compactMode]
    await store.initialize()
    expect(store.hostCapabilities).toEqual([HOST_CAPABILITY.compactMode])
    expect(store.hasHostCapability(HOST_CAPABILITY.tray)).toBe(false)
  })

  it('keeps the sources that succeeded and aggregates the ones that failed', async () => {
    routeRequests({
      'usage.getSnapshot': () => Promise.reject(new Error('读取用量失败')),
      'settings.get': appSettings({ checkForUpdates: false }),
      'rates.getCatalog': () => Promise.reject(new Error('费率目录损坏')),
    })

    const store = useDashboardStore()
    await store.initialize()

    // Settings still landed even though two siblings failed.
    expect(store.settings).not.toBeNull()
    expect(store.isLoading).toBe(false)
    expect(store.error).toContain('用量读取失败：读取用量失败')
    expect(store.error).toContain('费率目录读取失败：费率目录损坏')
  })

  it('does not let a failed host handshake abort the rest of the load', async () => {
    routeRequests({
      'app.initialize': () => Promise.reject(new Error('宿主未就绪')),
      'settings.get': appSettings({ checkForUpdates: false }),
    })

    const store = useDashboardStore()
    await store.initialize()

    expect(store.error).toContain('宿主初始化失败：宿主未就绪')
    expect(store.settings).not.toBeNull()
    expect(store.appVersion).toBe('development')
    expect(store.hostCapabilities).toEqual([])
    expect(store.hostPlatform).toBe('unknown')
  })

  it('checks for updates only when the setting is on', async () => {
    routeRequests({ 'settings.get': appSettings({ checkForUpdates: false }) })
    const store = useDashboardStore()
    await store.initialize()
    expect(mocks.request).not.toHaveBeenCalledWith('update.check', expect.anything())

    setActivePinia(createPinia())
    mocks.request.mockClear()
    routeRequests({
      'settings.get': appSettings({ checkForUpdates: true }),
      'update.check': { currentVersion: '1', isUpdateAvailable: false, isPrerelease: false, checkedAt: '', status: 'ok' },
    })
    const enabled = useDashboardStore()
    await enabled.initialize()
    expect(mocks.request).toHaveBeenCalledWith('update.check', { force: false })
  })
})

describe('stale response guarding', () => {
  it('discards an in-flight refresh once a runtime switch supersedes it', async () => {
    const slowRefresh = deferred<DashboardSnapshot>()
    const runtimeSwitch = deferred<DashboardSnapshot>()
    mocks.request.mockImplementation(async (method) => {
      if (method === 'usage.refresh') return slowRefresh.promise
      if (method === 'runtime.select') return runtimeSwitch.promise
      return snapshot()
    })

    const store = useDashboardStore()
    const refreshing = store.refresh()
    const switching = store.selectRuntime('claudeCode')

    // The newer selection resolves first and wins.
    const selected = snapshot({ runtime: 'claudeCode', refreshedAt: '2026-07-14T02:00:00Z' })
    runtimeSwitch.resolve(selected)
    await switching
    expect(store.snapshot).toEqual(selected)

    // The superseded refresh must not clobber it.
    slowRefresh.resolve(snapshot({ runtime: 'codex', refreshedAt: '2026-07-14T01:00:00Z' }))
    await refreshing
    expect(store.snapshot).toEqual(selected)
    expect(store.runtime).toBe('claudeCode')
  })

  it('does not surface an error from a superseded refresh', async () => {
    const slowRefresh = deferred<DashboardSnapshot>()
    const runtimeSwitch = deferred<DashboardSnapshot>()
    mocks.request.mockImplementation(async (method) => {
      if (method === 'usage.refresh') return slowRefresh.promise
      if (method === 'runtime.select') return runtimeSwitch.promise
      return snapshot()
    })

    const store = useDashboardStore()
    const refreshing = store.refresh()
    const switching = store.selectRuntime('claudeCode')

    runtimeSwitch.resolve(snapshot({ runtime: 'claudeCode' }))
    await switching

    slowRefresh.reject(new Error('过期刷新失败'))
    await refreshing

    expect(store.error).toBeNull()
    expect(store.isRefreshing).toBe(false)
  })

  it('ignores a pushed snapshot for a runtime the user is switching away from', async () => {
    const runtimeSwitch = deferred<DashboardSnapshot>()
    mocks.request.mockImplementation(async (method) => {
      if (method === 'runtime.select') return runtimeSwitch.promise
      if (method === 'settings.get') return appSettings({ checkForUpdates: false })
      if (method === 'app.initialize') return { appVersion: '1', platform: 'test', theme: 'dark', isPackaged: false, capabilities: [...DEMO_HOST_CAPABILITIES] }
      return snapshot()
    })

    const store = useDashboardStore()
    await store.initialize()
    const switching = store.selectRuntime('claudeCode')

    // A late push for the old runtime arrives mid-switch and must be dropped.
    emit('usage.snapshotChanged', snapshot({ runtime: 'codex', refreshedAt: '2026-07-14T03:00:00Z' }))
    expect(store.snapshot?.runtime).toBe('codex')
    expect(store.snapshot?.refreshedAt).not.toBe('2026-07-14T03:00:00Z')

    // A push for the runtime being switched to is accepted.
    emit('usage.snapshotChanged', snapshot({ runtime: 'claudeCode', refreshedAt: '2026-07-14T04:00:00Z' }))
    expect(store.snapshot?.runtime).toBe('claudeCode')
    expect(store.isRefreshing).toBe(false)

    runtimeSwitch.resolve(snapshot({ runtime: 'claudeCode' }))
    await switching
  })

  it('refuses to start a second refresh while one is running', async () => {
    const slowRefresh = deferred<DashboardSnapshot>()
    mocks.request.mockImplementation(async () => slowRefresh.promise)

    const store = useDashboardStore()
    const first = store.refresh()
    await store.refresh()

    expect(mocks.request).toHaveBeenCalledTimes(1)
    slowRefresh.resolve(snapshot())
    await first
  })

  it('skips a runtime selection that is already current', async () => {
    routeRequests({})
    const store = useDashboardStore()
    await store.selectRuntime('codex')
    expect(mocks.request).not.toHaveBeenCalled()
  })
})

describe('settings draft merging', () => {
  async function initialized(overrides: Partial<AppSettings> = {}) {
    routeRequests({ 'settings.get': appSettings({ checkForUpdates: false, ...overrides }) })
    const store = useDashboardStore()
    await store.initialize()
    return store
  }

  it('starts clean and turns dirty on the first edit', async () => {
    const store = await initialized()
    expect(store.settingsDirty).toBe(false)

    store.settingsDraft!.uiScalePercent = 130
    expect(store.settingsDirty).toBe(true)
  })

  it('keeps an unsaved edit when the host pushes an unrelated change', async () => {
    const store = await initialized({ uiScalePercent: 110, autoRefreshMinutes: 5 })
    store.settingsDraft!.uiScalePercent = 130

    emit('settings.changed', appSettings({ uiScalePercent: 110, autoRefreshMinutes: 15 }))

    // The host's change is the new baseline...
    expect(store.settings!.autoRefreshMinutes).toBe(15)
    expect(store.settings!.uiScalePercent).toBe(110)
    // ...but the user's in-progress edit survives on top of it.
    expect(store.settingsDraft!.autoRefreshMinutes).toBe(15)
    expect(store.settingsDraft!.uiScalePercent).toBe(130)
  })

  it('adopts the host value wholesale when the draft is clean', async () => {
    const store = await initialized({ uiScalePercent: 110 })

    emit('settings.changed', appSettings({ uiScalePercent: 125 }))

    expect(store.settings!.uiScalePercent).toBe(125)
    expect(store.settingsDraft!.uiScalePercent).toBe(125)
    expect(store.settingsDirty).toBe(false)
  })

  it('sends only the changed keys as a patch', async () => {
    const store = await initialized({ uiScalePercent: 110, autoRefreshMinutes: 5 })
    store.settingsDraft!.uiScalePercent = 130
    await store.saveSettings()

    const call = mocks.request.mock.calls.find(([method]) => method === 'settings.update')
    expect(call).toBeDefined()
    expect(call![1]).toEqual({ patch: { uiScalePercent: 130 } })
  })

  it('preserves an edit made while the save was in flight', async () => {
    const save = deferred<AppSettings>()
    routeRequests({
      'settings.get': appSettings({ checkForUpdates: false, uiScalePercent: 110, autoRefreshMinutes: 5 }),
      'settings.update': () => save.promise,
    })
    const store = useDashboardStore()
    await store.initialize()

    store.settingsDraft!.uiScalePercent = 130
    const saving = store.saveSettings()

    // User keeps typing while the host round-trip is outstanding.
    store.settingsDraft!.autoRefreshMinutes = 20

    save.resolve(appSettings({ uiScalePercent: 130, autoRefreshMinutes: 5 }))
    await saving

    expect(store.settings!.autoRefreshMinutes).toBe(5)
    expect(store.settingsDraft!.autoRefreshMinutes).toBe(20)
    expect(store.settingsDraft!.uiScalePercent).toBe(130)
  })

  it('restores the draft from the saved settings on reset', async () => {
    const store = await initialized({ uiScalePercent: 110 })
    store.settingsDraft!.uiScalePercent = 130
    store.resetSettingsDraft()

    expect(store.settingsDraft!.uiScalePercent).toBe(110)
    expect(store.settingsDirty).toBe(false)
  })

  it('surfaces a save failure without dropping the draft', async () => {
    routeRequests({
      'settings.get': appSettings({ checkForUpdates: false }),
      'settings.update': () => Promise.reject(new Error('写入被拒绝')),
    })
    const store = useDashboardStore()
    await store.initialize()
    store.settingsDraft!.uiScalePercent = 130

    await store.saveSettings()

    expect(store.error).toBe('写入被拒绝')
    expect(store.settingsDraft!.uiScalePercent).toBe(130)
    expect(store.isUpdatingSettings).toBe(false)
  })

  it('rolls the startup switch back to the last committed native state on save failure', async () => {
    routeRequests({
      'settings.get': appSettings({ checkForUpdates: false, startAtLogin: false }),
      'settings.update': () => Promise.reject(new Error('Windows 未应用开机启动设置')),
    })
    const store = useDashboardStore()
    await store.initialize()
    store.settingsDraft!.startAtLogin = true
    store.settingsDraft!.uiScalePercent = 130

    await store.saveSettings()

    expect(store.error).toBe('Windows 未应用开机启动设置')
    expect(store.settingsDraft!.startAtLogin).toBe(false)
    expect(store.settingsDraft!.uiScalePercent).toBe(130)
  })
})

describe('status strip controls', () => {
  it('does not call status-strip IPC when the host does not advertise it', async () => {
    routeRequests({
      'app.initialize': {
        appVersion: '1', platform: 'windows', theme: 'dark', isPackaged: true, capabilities: [],
      },
      'settings.get': appSettings({ checkForUpdates: false, statusStripEnabled: true }),
    })
    const store = useDashboardStore()

    await store.initialize()
    await store.previewStatusStrip()
    await store.recoverStatusStrip()
    await store.refreshStatusStripState()
    emit('statusStrip.stateChanged', {
      configuredEnabled: true,
      visible: true,
      positionLocked: true,
      hasManualPosition: true,
      positionMode: 'stale',
      displayName: 'stale',
      message: 'stale',
    })

    const methods = mocks.request.mock.calls.map(([method]) => method)
    expect(methods).not.toContain('statusStrip.getState')
    expect(methods).not.toContain('statusStrip.preview')
    expect(methods).not.toContain('statusStrip.recover')
    expect(store.statusStripState).toMatchObject({
      configuredEnabled: true,
      visible: false,
      positionMode: '当前不可用',
    })
  })

  it('adopts host-pushed visibility changes when a temporary preview expires', async () => {
    routeRequests({ 'settings.get': appSettings({ checkForUpdates: false, statusStripEnabled: false }) })
    const store = useDashboardStore()
    await store.initialize()

    emit('statusStrip.stateChanged', {
      configuredEnabled: false,
      visible: false,
      positionLocked: false,
      hasManualPosition: false,
      positionMode: '跟随 Codex',
      displayName: '尚未显示',
      message: '状态条当前已关闭。',
    })

    expect(store.statusStripState).toMatchObject({ visible: false, message: '状态条当前已关闭。' })
  })

  it('previews only status-strip draft fields without saving the settings draft', async () => {
    routeRequests({
      'settings.get': appSettings({ checkForUpdates: false, statusStripPositionLocked: false }),
      'statusStrip.preview': {
        configuredEnabled: false,
        visible: true,
        positionLocked: true,
        hasManualPosition: false,
        positionMode: '跟随 Codex',
        displayName: '主显示器 · DISPLAY1',
        message: '预览已显示 12 秒；不会保存当前草稿。',
      },
    })
    const store = useDashboardStore()
    await store.initialize()
    store.settingsDraft!.statusStripQuotaMode = 'used'
    store.settingsDraft!.statusStripShowTodayTokens = false
    store.settingsDraft!.statusStripPositionLocked = true

    await store.previewStatusStrip()

    expect(mocks.request).toHaveBeenCalledWith('statusStrip.preview', {
      patch: {
        statusStripQuotaMode: 'used',
        statusStripShowTodayTokens: false,
        statusStripPositionLocked: true,
      },
    })
    expect(mocks.request).not.toHaveBeenCalledWith('settings.update', expect.anything())
    expect(store.settings!.statusStripPositionLocked).toBe(false)
    expect(store.settingsDirty).toBe(true)
    expect(store.statusStripState?.visible).toBe(true)
  })

  it('recovers the strip without changing its configured enabled setting', async () => {
    routeRequests({
      'settings.get': appSettings({ checkForUpdates: false, statusStripEnabled: false }),
      'statusStrip.recover': {
        configuredEnabled: false,
        visible: true,
        positionLocked: false,
        hasManualPosition: false,
        positionMode: '跟随 Codex',
        displayName: '主显示器 · DISPLAY1',
        message: '状态条已找回并临时显示 12 秒；启用后才会常驻。',
      },
    })
    const store = useDashboardStore()
    await store.initialize()

    await store.recoverStatusStrip()

    expect(mocks.request).toHaveBeenCalledWith('statusStrip.recover', undefined)
    expect(store.settings!.statusStripEnabled).toBe(false)
    expect(store.settingsDraft!.statusStripEnabled).toBe(false)
    expect(store.statusStripState).toMatchObject({ visible: true, configuredEnabled: false })
  })
})

describe('local operations', () => {
  it.each(['rates.reset', 'rates.import', 'data.restore'])('keeps edits made before %s returns', async method => {
    const operation = deferred<unknown>()
    const current = appSettings({ uiScalePercent: 110, checkForUpdates: false })
    const updated = { ...current, uiScalePercent: 95 }
    routeRequests({ 'settings.get': current, [method]: () => operation.promise })
    const store = useDashboardStore()
    await store.initialize()
    const pending = store.runLocalOperation(method)
    emit('settings.changed', updated)
    store.settingsDraft!.theme = 'light'
    operation.resolve({ success: true, message: '完成', settings: updated })
    await pending
    expect(store.settings!.theme).toBe(current.theme)
    expect(store.settingsDraft!.theme).toBe('light')
    expect(store.settingsDraft!.uiScalePercent).toBe(95)
    expect(store.settingsDirty).toBe(true)
  })

  it('adopts settings and tolerates legacy todo data returned by the operation', async () => {
    routeRequests({
      'data.restore': {
        success: true,
        message: '已恢复',
        settings: appSettings({ uiScalePercent: 95 }),
        todos: [{ id: 't9', text: '恢复项', done: false, priority: 'low', createdAt: '2026-07-14T00:00:00Z' }],
      },
    })

    const store = useDashboardStore()
    const ok = await store.runLocalOperation('data.restore')

    expect(ok).toBe(true)
    expect(store.operationStatus).toBe('已恢复')
    expect(store.settings!.uiScalePercent).toBe(95)
    expect(store.settingsDirty).toBe(false)
  })

  it('refuses to run two operations at once', async () => {
    const slow = deferred<unknown>()
    mocks.request.mockImplementation(async () => slow.promise)

    const store = useDashboardStore()
    const first = store.runLocalOperation('diagnostics.export')
    const second = await store.runLocalOperation('data.backup')

    expect(second).toBe(false)
    expect(mocks.request).toHaveBeenCalledTimes(1)

    slow.resolve({ success: true, message: '完成' })
    await first
  })

  it('reports a thrown operation as a status message rather than an error banner', async () => {
    routeRequests({ 'diagnostics.export': () => Promise.reject(new Error('磁盘已满')) })
    const store = useDashboardStore()

    const ok = await store.runLocalOperation('diagnostics.export')

    expect(ok).toBe(false)
    expect(store.operationStatus).toBe('磁盘已满')
    expect(store.isRunningLocalOperation).toBe(false)
  })
})

describe('update check', () => {
  it('records a failed check as a status instead of throwing', async () => {
    routeRequests({ 'update.check': () => Promise.reject(new Error('网络不可达')) })
    const store = useDashboardStore()

    await store.checkForUpdates()

    expect(store.updateStatus).toMatchObject({
      currentVersion: 'unknown',
      isUpdateAvailable: false,
      status: '网络不可达',
    })
    expect(store.isCheckingUpdates).toBe(false)
  })

  it('ignores a second concurrent check', async () => {
    const slow = deferred<unknown>()
    mocks.request.mockImplementation(async () => slow.promise)

    const store = useDashboardStore()
    const first = store.checkForUpdates()
    await store.checkForUpdates()

    expect(mocks.request).toHaveBeenCalledTimes(1)
    slow.resolve({ currentVersion: '1', isUpdateAvailable: false, isPrerelease: false, checkedAt: '', status: 'ok' })
    await first
  })
})

describe('compact mode', () => {
  it('applies the host result to both settings and draft', async () => {
    routeRequests({ 'window.toggleCompact': { enabled: true } })
    const store = useDashboardStore()
    store.settings = appSettings({ compactMode: false })
    store.settingsDraft = appSettings({ compactMode: false })

    await store.toggleCompact()

    expect(store.compactMode).toBe(true)
    expect(store.settingsDraft!.compactMode).toBe(true)
    expect(store.settingsDirty).toBe(false)
  })

  it('follows a compact change pushed by the host', async () => {
    routeRequests({ 'settings.get': appSettings({ checkForUpdates: false, compactMode: false }) })
    const store = useDashboardStore()
    await store.initialize()

    emit('window.compactChanged', { enabled: true })

    expect(store.compactMode).toBe(true)
    expect(store.settingsDraft!.compactMode).toBe(true)
  })
})

describe('loadCombined', () => {
  const combined = { codex: runtimeRead(), claudeCode: runtimeRead() }

  it('drops cleared history immediately and keeps it out if the replacement read fails', async () => {
    const refreshed = deferred<unknown>()
    let reads = 0
    routeRequests({
      'usage.getCombined': () => ++reads === 1 ? combined : refreshed.promise,
      'data.clearHistory': { success: true, message: '已清理' },
    })
    const store = useDashboardStore()
    await store.loadCombined()
    await store.runLocalOperation('data.clearHistory')
    expect(store.combined).toBeNull()
    refreshed.reject(new Error('读取超时'))
    await vi.waitFor(() => expect(store.combinedError).toBe('读取超时'))
    expect(store.combined).toBeNull()
  })

  it('discards a read started before the history was cleared and retries with the cleared data', async () => {
    const oldRead = deferred<unknown>()
    let reads = 0
    routeRequests({
      'usage.getCombined': () => ++reads === 1 ? oldRead.promise : combined,
      'data.clearHistory': { success: true, message: '已清理' },
    })
    const store = useDashboardStore()
    const loading = store.loadCombined()
    await store.runLocalOperation('data.clearHistory')
    oldRead.resolve({ ...combined, codex: runtimeRead({ snapshot: snapshot({ diagnostics: ['old history'] }) }) })
    await loading
    expect(reads).toBe(2)
    expect(store.combined).toEqual(combined)
  })

  it('fetches both runtimes and stores them without touching the single-runtime slice', async () => {
    const loaded = snapshot({ refreshedAt: '2026-07-14T00:00:00Z' })
    routeRequests({ 'usage.getSnapshot': loaded, 'usage.getCombined': combined })
    const store = useDashboardStore()
    await store.initialize()

    await store.loadCombined()

    expect(store.combined).toEqual(combined)
    expect(store.combinedError).toBeNull()
    expect(store.snapshot).toEqual(loaded)
  })

  it('does not refetch once loaded unless forced', async () => {
    routeRequests({ 'usage.getCombined': combined })
    const store = useDashboardStore()

    await store.loadCombined()
    await store.loadCombined()
    await store.loadCombined(true)

    // Without the cache every switch back to the tab would pay for two disk reads
    // that each have a 90-second budget.
    expect(mocks.request.mock.calls.filter(([method]) => method === 'usage.getCombined')).toHaveLength(2)
  })

  it('ignores a second call while one is already in flight', async () => {
    // The host echoes a settings.update back as settings.changed, so an invalidation
    // can arrive while the reload it triggered is still running.
    const slow = deferred<unknown>()
    routeRequests({ 'usage.getCombined': () => slow.promise })
    const store = useDashboardStore()

    const first = store.loadCombined()
    const second = store.loadCombined(true)
    slow.resolve(combined)
    await Promise.all([first, second])

    expect(mocks.request.mock.calls.filter(([method]) => method === 'usage.getCombined')).toHaveLength(1)
  })

  it('keeps a combined failure out of the dashboard error banner', async () => {
    routeRequests({
      'usage.getCombined': () => Promise.reject(new Error('读取超时')),
    })
    const store = useDashboardStore()
    await store.initialize()

    await store.loadCombined()

    expect(store.combinedError).toBe('读取超时')
    expect(store.error).toBeNull()
    expect(store.snapshot).not.toBeNull()
  })

  it('discards an in-flight valuation when settings change and loads once with the latest settings', async () => {
    const first = deferred<unknown>()
    let reads = 0
    routeRequests({ 'usage.getCombined': () => ++reads === 1 ? first.promise : combined })
    const store = useDashboardStore()
    await store.initialize()
    const pending = store.loadCombined()
    emit('settings.changed', appSettings({ claudeMonthlySubscriptionAmount: 100 }))
    emit('settings.changed', appSettings({ claudeMonthlySubscriptionAmount: 110 }))
    first.reject(new Error('stale read'))
    await pending
    expect(reads).toBe(2)
    expect(store.combined).toEqual(combined)
    expect(store.combinedError).toBeNull()
  })

  it('reloads when the host reports a settings change', async () => {
    routeRequests({ 'usage.getCombined': combined, 'settings.get': appSettings({ checkForUpdates: false }) })
    const store = useDashboardStore()
    await store.initialize()
    await store.loadCombined()

    emit('settings.changed', appSettings({ checkForUpdates: false, amountPerThousandCredits: 99 }))
    await Promise.resolve()
    await Promise.resolve()

    // Rates change both runtimes' figures, so the cached pair is stale.
    expect(mocks.request.mock.calls.filter(([method]) => method === 'usage.getCombined')).toHaveLength(2)
  })

  it('does not reload on a settings change before the tab has ever been opened', async () => {
    routeRequests({ 'settings.get': appSettings({ checkForUpdates: false }) })
    const store = useDashboardStore()
    await store.initialize()

    emit('settings.changed', appSettings({ checkForUpdates: false, amountPerThousandCredits: 99 }))
    await Promise.resolve()

    expect(mocks.request.mock.calls.filter(([method]) => method === 'usage.getCombined')).toHaveLength(0)
  })

  it('leaves a pending runtime switch alone', async () => {
    // The two use separate generation counters on purpose: a combined reload landing
    // mid-switch must not cancel the switch, nor be cancelled by it.
    const switchTarget = snapshot({ runtime: 'claudeCode' })
    routeRequests({ 'usage.getCombined': combined, 'runtime.select': switchTarget })
    const store = useDashboardStore()
    await store.initialize()

    const selecting = store.selectRuntime('claudeCode')
    await store.loadCombined()
    await selecting

    expect(store.combined).toEqual(combined)
    expect(store.snapshot?.runtime).toBe('claudeCode')
  })
})

describe('error source', () => {
  it('marks only usage read failures, so the Antigravity view can still show failed actions', async () => {
    routeRequests({
      'usage.refresh': () => Promise.reject(new Error('读取超时')),
      'window.toggleCompact': () => Promise.reject(new Error('无法切换')),
    })
    const store = useDashboardStore()
    await store.initialize()
    expect(store.errorFromUsage).toBe(false)

    await store.refresh()
    expect(store.error).toContain('读取超时')
    expect(store.errorFromUsage).toBe(true)

    await store.toggleCompact()
    expect(store.error).toContain('无法切换')
    expect(store.errorFromUsage).toBe(false)

    emit('usage.refreshFailed', { message: '后台刷新失败' })
    expect(store.errorFromUsage).toBe(true)
  })
})
