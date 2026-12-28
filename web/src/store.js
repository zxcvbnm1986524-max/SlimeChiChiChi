import { reactive, nextTick } from 'vue'
import { call, on, isBridge } from './bridge'
import { wallpaperPalette, themeKey } from './theme'

export const PAGE_ORDER = ['memory', 'disk', 'hardware', 'tools']

export const PAGE_META = {
  memory: { key: 'memory', title: '内存优化', sub: '释放闲置工作集', icon: 'memory', accent: '#2F5BD0' },
  disk: { key: 'disk', title: '硬盘清理', sub: '预览勾选再清理', icon: 'disk', accent: '#0B8A78' },
  hardware: { key: 'hardware', title: '硬件检测', sub: '频率 · 风扇 · 温度', icon: 'hardware', accent: '#5A46D0' },
  tools: { key: 'tools', title: '系统工具', sub: '电池 · 自启动 · 关机', icon: 'tools', accent: '#A06C08' }
}

function emptyDisk() {
  return {
    drives: [], cats: [], foundBytes: 0, foundCount: 0, selectedBytes: 0, selectedCount: 0,
    hasScanned: false, scanning: false, cleaning: false,
    scanStep: 0, scanTotal: 0, scanName: '', cleanStep: 0, cleanTotal: 0, cleanName: '',
    run: 0, rev: 0, lastClean: null
  }
}

function emptyDiskItems() {
  return { catId: '', total: 0, rev: 0, sort: 'size', items: [], loading: false }
}

function emptyTheme() {
  return { light: false, accent: '#4A7AFF', fromSystem: false, wall: null, live: false }
}

export const state = reactive({
  ready: false,
  simulated: !isBridge,
  version: '5.2.0',
  page: 'memory',
  isAdmin: false,
  deep: false,
  rememberAdmin: false,
  autoStart: false,
  startupPath: '',
  startupCommand: '',
  sysTheme: emptyTheme(),
  snapshot: null,
  hw: { cpu: 0, gpu: 0, clock: 0, hasGpu: false },
  hwFull: null,
  history: [],
  lastResult: null,
  resultAt: 0,
  busy: false,
  shutdown: { active: false, deadlineUtc: null, minutes: 25 },
  shutdownPresets: [15, 30, 60, 120, 240],
  shutdownMin: 1,
  shutdownMax: 1440,
  disk: emptyDisk(),
  diskRun: 0,
  diskProg: null, // live progress of the current scan / clean run
  diskSel: '', // category shown in the item panel
  diskSort: 'size',
  diskItems: emptyDiskItems(),
  diskOpenRequests: 0,
  toasts: [],
  closing: false
})

let toastSeq = 0

export function pushToast(message, error) {
  const text = String(message == null ? '' : message).trim()
  if (!text) return
  const id = ++toastSeq
  state.toasts.push({ id, message: text, error: !!error, leaving: false })
  // Keep the stack short: at most three toasts on screen at once.
  while (state.toasts.length > 3) state.toasts.shift()
  setTimeout(() => {
    const t = state.toasts.find((x) => x.id === id)
    if (t) t.leaving = true
  }, 4600)
  setTimeout(() => {
    const i = state.toasts.findIndex((x) => x.id === id)
    if (i >= 0) state.toasts.splice(i, 1)
  }, 4950)
}

function errText(err) {
  return err && err.message ? err.message : String(err || '操作失败')
}

// ------------------------------------------------------------------ memory

function applySnapshot(s) {
  if (s && typeof s === 'object') state.snapshot = s
}

function applyHw(h) {
  if (h && typeof h === 'object') state.hw = Object.assign({}, state.hw, h)
}

function applyResult(payload) {
  payload = payload || {}
  state.busy = false
  if (Array.isArray(payload.history)) state.history = payload.history
  if (payload.snapshot) state.snapshot = payload.snapshot
  if (payload.hw) applyHw(payload.hw)
  const r = payload.result
  if (!r) return
  if (r.success) {
    state.lastResult = r
    state.resultAt = Date.now()
  } else {
    state.lastResult = null
    pushToast(r.error || '优化失败', true)
  }
}

// ------------------------------------------------------------------ system theme

const HEX6 = /^#[0-9a-fA-F]{6}$/

function cleanWall(w) {
  if (!w || typeof w !== 'object' || !w.fromWall) return null
  if (typeof w.base !== 'string' || !HEX6.test(w.base)) return null
  const colors = (Array.isArray(w.colors) ? w.colors : [])
    .filter((c) => typeof c === 'string' && HEX6.test(c))
    .slice(0, 5)
    .map((c) => c.toUpperCase())
  const bg = typeof w.bg === 'string' && HEX6.test(w.bg) ? w.bg.toUpperCase() : ''
  return { fromWall: true, base: w.base.toUpperCase(), bg, colors }
}

function applyTheme(t) {
  if (!t || typeof t !== 'object') return
  const accent = typeof t.accent === 'string' && /^#[0-9a-fA-F]{6}$/.test(t.accent) ? t.accent.toUpperCase() : '#4A7AFF'
  const next = { light: !!t.light, accent, fromSystem: !!t.fromSystem, wall: cleanWall(t.wall), live: !!t.live }
  const cur = state.sysTheme
  if (themeKey(cur) === themeKey(next)) return
  const first = !state.ready
  state.sysTheme = next
  if (typeof document === 'undefined') return
  document.body.style.background = next.live ? 'transparent' : wallpaperPalette(next).appBg
  if (first) return
  // The wallpaper colours changed: let every glass surface re-sample its backdrop once.
  nextTick(() => {
    const hosts = document.querySelectorAll('[data-glass-host]')
    for (const el of hosts) {
      try { el.dispatchEvent(new Event('glass-refresh')) } catch (err) { /* ignore */ }
    }
  })
}

// ------------------------------------------------------------------ disk cleanup

function applyDisk(d) {
  if (!d || typeof d !== 'object') return
  const base = emptyDisk()
  for (const k of Object.keys(d)) base[k] = d[k]
  state.disk = base
  patchItemsSelection()
}

// The item panel keeps a snapshot of the loaded rows; when a whole category is selected or
// cleared, mirror that onto the rows so checkmarks stay in sync without reloading 300 rows.
function patchItemsSelection() {
  const it = state.diskItems
  if (!it.catId || !it.items.length) return
  const cat = state.disk.cats.find((c) => c.id === it.catId)
  if (state.disk.scanning || state.disk.cleaning) return
  if (!cat) { state.diskItems = emptyDiskItems(); return }
  // Host convention: 0 = none, 1 = all, 2 = indeterminate (some selected).
  if (cat.checkState === 1) { if (it.items.some((x) => !x.sel)) it.items.forEach((x) => { x.sel = true }) }
  else if (cat.checkState === 0) { if (it.items.some((x) => x.sel)) it.items.forEach((x) => { x.sel = false }) }
}

function onDiskProgress(p) {
  if (!p || typeof p !== 'object') return
  if (p.begin) {
    state.diskRun = Number(p.run) || 0
    state.diskProg = {
      run: state.diskRun, phase: p.phase === 'clean' ? 'clean' : 'scan',
      step: Number(p.step) || 0, total: Number(p.total) || 0, name: p.name || '', foundBytes: Number(p.foundBytes) || 0
    }
    state.disk.run = state.diskRun
    if (p.phase === 'clean') {
      state.disk.cleaning = true
      state.disk.cleanStep = 0
      state.disk.cleanTotal = Number(p.total) || 0
      state.disk.cleanName = ''
    } else {
      state.disk.scanning = true
      state.disk.scanStep = 0
      state.disk.scanTotal = Number(p.total) || 0
      state.disk.scanName = ''
    }
    return
  }
  if ((Number(p.run) || 0) !== state.diskRun) return
  const cur = state.diskProg || { run: state.diskRun, phase: 'scan', step: 0, total: 0, name: '', foundBytes: 0 }
  state.diskProg = {
    run: cur.run, phase: cur.phase,
    step: Number(p.step) || 0, total: Number(p.total) || cur.total,
    name: p.name || '', foundBytes: p.foundBytes != null ? Number(p.foundBytes) || 0 : cur.foundBytes
  }
  if (cur.phase === 'clean') {
    state.disk.cleanStep = state.diskProg.step
    state.disk.cleanName = state.diskProg.name
  } else {
    state.disk.scanStep = state.diskProg.step
    state.disk.scanName = state.diskProg.name
  }
}

export async function refreshDisk() {
  try {
    const d = await call('diskState')
    applyDisk(d)
  } catch (err) {
    pushToast('读取磁盘清理状态失败：' + errText(err), true)
  }
}

export async function scanDisk() {
  if (state.disk.scanning || state.disk.cleaning) return null
  state.diskItems = emptyDiskItems()
  state.diskSel = ''
  state.disk.scanning = true
  state.disk.hasScanned = false
  state.disk.scanStep = 0
  state.disk.scanTotal = state.disk.cats.length
  state.disk.scanName = ''
  state.diskProg = { run: state.diskRun, phase: 'scan', step: 0, total: state.disk.cats.length, name: '', foundBytes: 0 }
  try {
    const r = await call('diskScan')
    if (r && r.run === state.diskRun || !r || r.run == null) {
      if (r && r.disk) applyDisk(r.disk)
    }
    if (r && r.error) pushToast(r.error, true)
    else if (r && r.cancelled) pushToast('已取消扫描，已扫描的类别仍可查看。', false)
    else if (r && r.disk) {
      const n = r.disk.foundCount || 0
      pushToast(n > 0 ? '扫描完成，发现 ' + n + ' 项可清理内容。' : '扫描完成，没有发现可清理的内容。', false)
    }
    return r
  } catch (err) {
    state.disk.scanning = false
    pushToast('扫描失败：' + errText(err), true)
    return null
  }
}

export async function loadDiskItems(catId, sort) {
  if (!catId) return
  if (sort) state.diskSort = sort
  const mode = state.diskSort || 'size'
  if (!state.diskItems.catId || state.diskItems.catId !== catId) state.diskItems = emptyDiskItems()
  state.diskItems.catId = catId
  state.diskItems.loading = true
  try {
    const r = await call('diskItems', { catId, limit: 300, sort: mode })
    if (state.diskSel !== catId) return
    state.diskItems = {
      catId, total: Number(r && r.total) || 0, rev: Number(r && r.rev) || 0, sort: (r && r.sort) || mode,
      items: r && Array.isArray(r.items) ? r.items : [], loading: false
    }
    patchItemsSelection()
  } catch (err) {
    state.diskItems.loading = false
    pushToast('读取文件列表失败：' + errText(err), true)
  }
}

export function selectDiskCategory(catId) {
  if (state.diskSel === catId && state.diskItems.catId === catId) return
  state.diskSel = catId
  loadDiskItems(catId, state.diskSort)
}

export async function toggleDiskCat(catId, selected) {
  if (state.disk.scanning || state.disk.cleaning) return
  try {
    applyDisk(await call('diskSelect', { catId, selected: !!selected }))
  } catch (err) {
    pushToast('更新勾选失败：' + errText(err), true)
  }
}

export async function selectAllDisk(mode) {
  if (state.disk.scanning || state.disk.cleaning) return
  try {
    applyDisk(await call('diskSelectAll', { mode }))
  } catch (err) {
    pushToast('更新勾选失败：' + errText(err), true)
  }
}

export async function toggleDiskItem(catId, index, selected) {
  if (state.disk.scanning || state.disk.cleaning) return
  const row = state.diskItems.catId === catId ? state.diskItems.items.find((x) => x.i === index) : null
  const before = row ? !!row.sel : null
  if (row) row.sel = !!selected
  try {
    applyDisk(await call('diskToggleItem', { catId, index, selected: !!selected }))
  } catch (err) {
    if (row && before != null) row.sel = before
    pushToast('更新勾选失败：' + errText(err), true)
  }
}

export async function cleanDisk() {
  if (state.disk.scanning || state.disk.cleaning) return null
  if (!state.disk.hasScanned) { pushToast('请先扫描，再清理勾选的内容。', false); return null }
  if (!state.disk.selectedCount) { pushToast('还没有勾选要清理的内容。', false); return null }
  state.disk.cleaning = true
  state.disk.cleanStep = 0
  state.disk.cleanTotal = state.disk.selectedCount
  state.disk.cleanName = ''
  state.diskProg = { run: state.diskRun, phase: 'clean', step: 0, total: state.disk.selectedCount, name: '', foundBytes: 0 }
  try {
    const r = await call('diskClean')
    const result = r && r.result ? r.result : null
    if (r && r.disk) applyDisk(r.disk)
    if (result) {
      const errors = Array.isArray(result.errors) ? result.errors.length : 0
      if (r.cancelled) pushToast('已取消清理，已处理的内容不受影响。', false)
      else if (errors > 0 && !result.deleted) pushToast('清理未完成：' + result.errors[0], true)
      else if (errors > 0) pushToast('清理完成，但有 ' + errors + ' 项未能删除。', true)
      else pushToast('清理完成，已释放 ' + fmtBytesLocal(result.freed) + '。', false)
    }
    if (state.diskSel) await loadDiskItems(state.diskSel, state.diskSort)
    return r
  } catch (err) {
    state.disk.cleaning = false
    pushToast('清理失败：' + errText(err), true)
    return null
  }
}

export async function cancelDisk() {
  try { await call('diskCancel') } catch (err) { /* the run's own reply reports the outcome */ }
}

export async function openDiskPath(path) {
  if (!path) return
  try {
    await call('diskOpen', { path })
  } catch (err) {
    pushToast('无法打开位置：' + errText(err), true)
  }
}

function fmtBytesLocal(bytes) {
  const v = Math.abs(Number(bytes) || 0)
  if (v >= 1024 * 1024 * 1024) return (v / 1024 / 1024 / 1024).toFixed(2) + ' GB'
  if (v >= 1024 * 1024) return (v / 1024 / 1024).toFixed(v >= 100 * 1024 * 1024 ? 0 : 1) + ' MB'
  if (v >= 1024) return (v / 1024).toFixed(0) + ' KB'
  return Math.round(v) + ' B'
}

// ------------------------------------------------------------------ hardware

function applyHwFull(h) {
  if (h && typeof h === 'object') state.hwFull = h
}

export async function refreshHwFull() {
  try {
    const h = await call('hwFull')
    applyHwFull(h)
  } catch (err) {
    pushToast('读取硬件数据失败：' + errText(err), true)
  }
}

export async function copyHwReport() {
  try {
    const r = await call('copyReport')
    if (r && (r.message || r.error)) pushToast(r.error || r.message, false)
    return r
  } catch (err) {
    pushToast('复制失败：' + errText(err), true)
    return null
  }
}

// ------------------------------------------------------------------ system tools

export async function setAutoStart(enabled) {
  try {
    const r = await call('setAutoStart', { enabled: !!enabled })
    if (r && typeof r.autoStart === 'boolean') state.autoStart = r.autoStart
    if (r && (r.error || r.message)) pushToast(r.error || r.message, !!(r && r.error))
    return r
  } catch (err) {
    pushToast('设置开机自启动失败：' + errText(err), true)
    return null
  }
}

function applyShutdown(s) {
  state.shutdown = Object.assign({ active: false, deadlineUtc: null, minutes: 25 }, s || {})
}

export async function scheduleShutdown(minutes) {
  try {
    const r = await call('scheduleShutdown', { minutes: Number(minutes) })
    if (r && r.shutdown && !r.error) applyShutdown(r.shutdown)
    if (r && (r.error || r.message)) pushToast(r.error || r.message, !!(r && r.error))
    return r
  } catch (err) {
    pushToast('设置定时关机失败：' + errText(err), true)
    return null
  }
}

export async function cancelShutdown() {
  try {
    const r = await call('cancelShutdown')
    if (r && r.shutdown && !r.error) applyShutdown(r.shutdown)
    if (r && (r.error || r.message)) pushToast(r.error || r.message, !!(r && r.error))
    return r
  } catch (err) {
    pushToast('取消定时关机失败：' + errText(err), true)
    return null
  }
}

// The host re-reads the real Windows shutdown state when ready is called again.
export async function refreshShutdown() {
  try {
    const data = await call('ready')
    if (data && data.shutdown) applyShutdown(data.shutdown)
    return data && data.shutdown ? data.shutdown : null
  } catch (err) {
    return null
  }
}

export async function openDriver(gpuIndex) {
  try {
    const r = await call('openDriver', { gpuIndex: Number(gpuIndex) || 0 })
    if (r && (r.error || r.message)) pushToast(r.error || r.message, !!(r && r.error))
    return r
  } catch (err) {
    pushToast('无法打开驱动页面：' + errText(err), true)
    return null
  }
}

// ------------------------------------------------------------------ init

function applyInit(data) {
  data = data || {}
  state.version = data.version || state.version
  if (data.page && PAGE_META[data.page]) state.page = data.page
  state.isAdmin = !!data.isAdmin
  state.deep = !!data.deep
  state.rememberAdmin = !!data.rememberAdmin
  state.autoStart = !!data.autoStart
  state.startupPath = data.startupPath || ''
  state.startupCommand = data.startupCommand || ''
  if (Array.isArray(data.shutdownPresets) && data.shutdownPresets.length) state.shutdownPresets = data.shutdownPresets
  if (data.shutdownMin > 0) state.shutdownMin = data.shutdownMin
  if (data.shutdownMax > 0) state.shutdownMax = data.shutdownMax
  applyTheme(data.sysTheme)
  state.history = Array.isArray(data.history) ? data.history : []
  state.lastResult = data.lastResult || null
  state.resultAt = state.lastResult ? Date.now() : 0
  if (data.snapshot) state.snapshot = data.snapshot
  if (data.hw) applyHw(data.hw)
  if (data.hwFull) applyHwFull(data.hwFull)
  if (data.disk) applyDisk(data.disk)
  if (data.shutdown) applyShutdown(data.shutdown)
  if (Array.isArray(data.toasts)) {
    for (const t of data.toasts) pushToast(t.message, t.error)
  }
  state.ready = true
}

export async function initStore() {
  on('snapshot', applySnapshot)
  on('hw', applyHw)
  on('hwFull', applyHwFull)
  on('diskProgress', onDiskProgress)
  on('theme', applyTheme)
  on('toast', (t) => { if (t) pushToast(t.message, t.error) })
  // Alt+F4 / taskbar close: the host asks the page to play its close animation first.
  on('closeRequested', () => { closeWindow() })
  try {
    const data = await call('ready')
    applyInit(data)
  } catch (err) {
    state.ready = true
    pushToast('初始化失败：' + errText(err), true)
  }
}

export function setPage(page) {
  if (!PAGE_META[page] || page === state.page) return
  state.page = page
  call('nav', { page }).catch(() => {})
}

export async function optimize() {
  if (state.busy) return
  if (state.page !== 'memory') setPage('memory')
  state.busy = true
  state.lastResult = null
  try {
    const payload = await call('optimize', { deep: state.isAdmin && state.deep })
    applyResult(payload)
  } catch (err) {
    state.busy = false
    pushToast('优化过程中出现异常：' + errText(err), true)
  }
}

export function toggleDeep() {
  if (state.busy) return
  if (!state.isAdmin) {
    pushToast('清理系统缓存需要管理员权限，请先切换权限。', false)
    return
  }
  const next = !state.deep
  state.deep = next
  call('setDeep', { value: next }).then((r) => {
    if (r && typeof r.deep === 'boolean' && r.deep !== state.deep && !state.busy) state.deep = r.deep
  }).catch((err) => {
    state.deep = !next
    pushToast('保存深度清理设置失败：' + err.message, true)
  })
}

export async function toggleRememberAdmin() {
  if (state.busy) return
  if (!state.isAdmin) { elevate(); return }
  try {
    const r = await call('toggleRememberAdmin')
    state.rememberAdmin = !!(r && r.rememberAdmin)
    if (r && (r.message || r.error)) pushToast(r.error || r.message, !!r.error)
  } catch (err) {
    pushToast('未能记住管理员模式：' + err.message, true)
  }
}

export async function elevate() {
  if (state.busy || state.isAdmin) return
  try {
    const r = await call('elevate')
    if (r && r.message) pushToast(r.message, false)
  } catch (err) {
    pushToast(err.message, true)
  }
}

export function minimizeWindow() {
  call('minimize').catch(() => {})
}

export function dragWindow() {
  call('drag').catch(() => {})
}

let closingTimer = 0
export function closeWindow() {
  if (state.closing) return
  state.closing = true
  clearTimeout(closingTimer)
  closingTimer = setTimeout(() => {
    call('close').catch(() => { state.closing = false })
  }, 130)
}
