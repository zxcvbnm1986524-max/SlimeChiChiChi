// Bridge between the Vue UI and the C# host (WebView2 postMessage).
// When opened in a normal browser (dev / screenshots), a small demo backend answers instead.
const wv = typeof window !== 'undefined' && window.chrome && window.chrome.webview ? window.chrome.webview : null
export const isBridge = !!wv

const MB = 1024 * 1024
const GB = 1024 * MB
const DAY = 86400000

const clone = (o) => JSON.parse(JSON.stringify(o))
const round1 = (v) => Math.round(v * 10) / 10
const clamp = (v, a, b) => Math.min(b, Math.max(a, v))

function rng(seed) {
  let a = seed >>> 0
  return () => {
    a = (a + 0x6D2B79F5) | 0
    let t = Math.imul(a ^ (a >>> 15), 1 | a)
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296
  }
}

function snapshotOf(used, total) {
  const avail = total - used
  return {
    total,
    avail,
    used,
    ratio: total > 0 ? used / total : 0,
    commit: used + Math.round(1.4 * GB),
    commitLimit: total + Math.round(4 * GB),
    cache: Math.round(3.6 * GB)
  }
}

// ------------------------------------------------------------------ demo disk cleanup model

const CAT_DEFS = [
  {
    id: 'user_temp', name: '用户临时文件', desc: '应用运行期间产生的临时文件（%TEMP%），可安全清理，正在占用的会自动跳过。', risk: 'safe', riskLabel: '安全',
    requiresAdmin: false, defaultChecked: true, target: 318 * MB, count: 26, seed: 11, maxDays: 40,
    pattern: (r, i) => {
      const k = ['tmp', 'log', 'dat', 'bin'][i % 4]
      const name = ['tmp', '~WRD', 'app-cache-', 'pip-unpack-'][i % 4] + (1000 + Math.floor(r() * 8999)) + '.' + k
      return { name, hint: 'AppData\\Local\\Temp\\' + name, ext: k, path: 'C:\\Users\\User\\AppData\\Local\\Temp\\' + name }
    }
  },
  {
    id: 'sys_temp', name: '系统临时文件', desc: 'Windows 系统级临时目录（Windows\\Temp），部分文件需要管理员权限才能删除。', risk: 'safe', riskLabel: '安全',
    requiresAdmin: true, defaultChecked: true, target: 486 * MB, count: 19, seed: 22, maxDays: 60,
    pattern: (r, i) => {
      const k = ['tmp', 'cab', 'log', 'msp'][i % 4]
      const name = ['MSI', 'setuphost_', 'WindowsUpdate', 'CbsPersist_', 'dd_' + (1000 + Math.floor(r() * 899))][i % 5] + (100000 + Math.floor(r() * 899999)) + '.' + k
      const day = String(1 + Math.floor(r() * 27)).padStart(2, '0')
      return { name, hint: 'Windows\\Temp\\' + (i % 3 === 2 ? day + '-' + day + '-2026\\' : '') + name, ext: k, path: 'C:\\Windows\\Temp\\' + name }
    }
  },
  {
    id: 'recycle_bin', name: '回收站', desc: '清空后文件将被永久删除，请确认回收站中没有需要恢复的内容。', risk: 'caution', riskLabel: '注意',
    requiresAdmin: false, defaultChecked: false, isRecycleBin: true, target: Math.round(1.4 * GB), count: 1, seed: 33,
    virtual: { name: '回收站内全部项目（37 个）', hint: '清空回收站后不可恢复' }
  },
  {
    id: 'browser_cache', name: '浏览器缓存', desc: '仅清理 Chrome / Edge / Brave / Firefox 的网页与脚本缓存，绝不触碰密码、书签与登录状态。', risk: 'safe', riskLabel: '安全',
    requiresAdmin: false, defaultChecked: true, target: 780 * MB, count: 32, seed: 44, maxDays: 25,
    pattern: (r, i) => {
      const browser = i % 3 === 0 ? 'Microsoft\\Edge' : 'Google\\Chrome'
      const sub = ['Cache\\Cache_Data\\', 'Code Cache\\js\\', 'GPUCache\\', 'Service Worker\\CacheStorage\\'][i % 4]
      const ext = i % 4 === 0 ? 'bin' : i % 4 === 1 ? 'js' : i % 4 === 2 ? 'dat' : 'cc'
      const name = ['f_', 'data_', 'c_', 'entry_'][i % 4] + Array.from({ length: 6 }, () => '0123456789abcdef'[Math.floor(r() * 16)]).join('')
      return { name: name.slice(0, 22), hint: browser + '\\User Data\\Default\\' + sub, ext, path: 'C:\\Users\\User\\AppData\\Local\\' + browser + '\\User Data\\Default\\' + sub + name }
    }
  },
  {
    id: 'shader_cache', name: '显卡与 DirectX 缓存', desc: 'DirectX / NVIDIA / Intel / AMD 着色器缓存。安全可删，但游戏下次启动可能重新编译着色器。', risk: 'caution', riskLabel: '注意',
    requiresAdmin: false, defaultChecked: false, target: 412 * MB, count: 12, seed: 55, maxDays: 70,
    pattern: (r, i) => {
      const vendor = i % 2 === 0 ? 'NVIDIA\\DXCache\\' : 'D3DSCache\\'
      const k = ['bin', 'd3d', 'nvph', 'bin'][i % 4]
      const name = vendor.split('\\')[0].toLowerCase() + '_' + (100000 + Math.floor(r() * 899999)).toString(16) + '.' + k
      return { name, hint: 'AppData\\Local\\' + vendor, ext: k, path: 'C:\\Users\\User\\AppData\\Local\\' + vendor + name }
    }
  },
  {
    id: 'thumb_cache', name: '系统缩略图缓存', desc: '资源管理器缓存的图片与视频缩略图（thumbcache_*.db），删除后浏览文件夹会自动重建。', risk: 'safe', riskLabel: '安全',
    requiresAdmin: false, defaultChecked: true, target: 94 * MB, count: 8, seed: 66, maxDays: 80,
    pattern: (r, i) => {
      const names = ['thumbcache_32.db', 'thumbcache_96.db', 'thumbcache_256.db', 'thumbcache_1024.db', 'thumbcache_wide.db', 'iconcache_16.db', 'iconcache_48.db', 'iconcache_256.db']
      const name = names[i % names.length]
      return { name, hint: 'Explorer\\' + name, ext: 'db', path: 'C:\\Users\\User\\AppData\\Local\\Microsoft\\Windows\\Explorer\\' + name }
    }
  },
  {
    id: 'crash_logs', name: '错误报告与转储', desc: '系统崩溃转储文件（CrashDumps）和 Windows 错误报告归档。', risk: 'safe', riskLabel: '安全',
    requiresAdmin: false, defaultChecked: true, target: 208 * MB, count: 9, seed: 77, maxDays: 120,
    pattern: (r, i) => {
      const app = ['EXCEL.EXE', 'msedge.exe', 'WeChat.exe', 'explorer.exe', 'slime.exe'][i % 5]
      const name = app + '.' + (1000 + Math.floor(r() * 8999)) + '.dmp'
      return { name, hint: 'CrashDumps\\' + (i % 2 === 0 ? name : 'ReportArchive\\' + name), ext: 'dmp', path: 'C:\\Users\\User\\AppData\\Local\\CrashDumps\\' + name }
    }
  },
  {
    id: 'windows_update', name: 'Windows 更新缓存', desc: '已下载的 Windows 更新安装包缓存（SoftwareDistribution\\Download），通常需要管理员权限。', risk: 'caution', riskLabel: '注意',
    requiresAdmin: true, defaultChecked: false, target: Math.round(2.6 * GB), count: 10, seed: 88, maxDays: 150,
    pattern: (r, i) => {
      const kind = ['Windows11.0-KB', 'windows10.0-kb', 'SSU-', 'Windows11.0-KB'][i % 4]
      const name = kind + (5030000 + Math.floor(r() * 9999)) + '-' + ['x64', 'arm64', 'x64', 'x86'][i % 4] + '.' + (i % 3 === 0 ? 'msu' : 'cab')
      return { name, hint: 'SoftwareDistribution\\Download\\' + name.slice(0, 14) + '…', ext: i % 3 === 0 ? 'msu' : 'cab', path: 'C:\\Windows\\SoftwareDistribution\\Download\\' + name }
    }
  },
  {
    id: 'old_downloads', name: '旧下载安装包', desc: '「下载」文件夹中超过 30 天的 .exe/.msi/.msix/.zip/.7z 文件。默认不勾选，请逐项确认。', risk: 'confirm', riskLabel: '需确认',
    requiresAdmin: false, defaultChecked: false, target: Math.round(1.9 * GB), count: 7, seed: 99, maxDays: 420,
    pattern: (r, i) => {
      const list = [
        ['Setup_WeChat_3.9.9.exe', 'exe'], ['node-v20.11.0-x64.msi', 'msi'], ['Photoshop_2023_Portable.zip', 'zip'],
        ['SteamSetup.exe', 'exe'], ['VSCodeUserSetup-x64-1.86.exe', 'exe'], ['project-backup-2025.zip', 'zip'], ['打印机驱动_完整包.rar', 'rar']
      ]
      const name = list[i % list.length][0]
      return { name, hint: 'Downloads\\' + name, ext: list[i % list.length][1], path: 'C:\\Users\\User\\Downloads\\' + name }
    }
  }
]

function buildItems(def) {
  const rnd = rng(def.seed)
  const now = Date.now()
  if (def.virtual) {
    return [{ name: def.virtual.name, hint: def.virtual.hint, ext: '', size: def.target, date: now - 2 * DAY, sel: false, virtual: true, path: 'shell:RecycleBinFolder' }]
  }
  const n = def.count
  const weights = []
  for (let i = 0; i < n; i++) weights.push(0.35 + rnd() * 1.3)
  if (n > 4) weights[0] *= 3.2
  let sum = 0
  for (const w of weights) sum += w
  const out = []
  for (let i = 0; i < n; i++) {
    const p = def.pattern(rnd, i)
    out.push({
      name: p.name, hint: p.hint, ext: p.ext || '', size: Math.max(1024, Math.round(def.target * weights[i] / sum)),
      date: now - Math.round((0.15 + rnd() * (def.maxDays || 90)) * DAY), sel: false, virtual: false, path: p.path
    })
  }
  return out
}

const diskDemo = {
  run: 0, rev: 0, hasScanned: false, scanning: false, cleaning: false,
  scanStep: 0, scanTotal: 0, scanName: '', cleanStep: 0, cleanTotal: 0, cleanName: '',
  lastClean: null, scanCancel: false, cleanCancel: false, cats: [],
  drives: [
    { name: 'C:', label: '系统', fs: 'NTFS', total: Math.round(476.8 * GB), free: Math.round(158.4 * GB), used: Math.round(318.4 * GB), ratio: 318.4 / 476.8 },
    { name: 'D:', label: '资料', fs: 'NTFS', total: Math.round(953.9 * GB), free: Math.round(111.8 * GB), used: Math.round(842.1 * GB), ratio: 842.1 / 953.9 }
  ]
}

function initDiskDemo() {
  diskDemo.cats = CAT_DEFS.map((def) => ({ def, items: buildItems(def), scanCompleted: false, scanning: false }))
}

function findCat(id) {
  for (const c of diskDemo.cats) if (c.def.id === id) return c
  return null
}

function diskStateData() {
  const busy = diskDemo.scanning || diskDemo.cleaning
  let foundBytes = 0, foundCount = 0, selectedBytes = 0, selectedCount = 0
  const cats = diskDemo.cats.map((c) => {
    let totalBytes = 0, selCount = 0, selBytes = 0
    for (const it of c.items) {
      totalBytes += it.size
      if (it.sel) { selCount++; selBytes += it.size }
    }
    if (busy || !c.scanCompleted) { selCount = 0; selBytes = 0 }
    // Same convention as the C# host: 0 = none, 1 = all, 2 = indeterminate.
    const check = busy || !c.scanCompleted || selCount === 0 ? 0 : (selCount === c.items.length ? 1 : 2)
    foundBytes += totalBytes
    foundCount += c.items.length
    selectedBytes += selBytes
    selectedCount += selCount
    return {
      id: c.def.id, name: c.def.name, desc: c.def.desc, risk: c.def.risk, riskLabel: c.def.riskLabel,
      requiresAdmin: !!c.def.requiresAdmin, defaultChecked: !!c.def.defaultChecked, isRecycleBin: !!c.def.isRecycleBin,
      totalBytes, totalCount: c.items.length, scanCompleted: c.scanCompleted, scanning: c.scanning,
      selectedCount: selCount, selectedBytes: selBytes, checkState: check
    }
  })
  return {
    drives: clone(diskDemo.drives), cats, foundBytes, foundCount, selectedBytes, selectedCount,
    hasScanned: diskDemo.hasScanned, scanning: diskDemo.scanning, cleaning: diskDemo.cleaning,
    scanStep: diskDemo.scanStep, scanTotal: diskDemo.scanTotal, scanName: diskDemo.scanName,
    cleanStep: diskDemo.cleanStep, cleanTotal: diskDemo.cleanTotal, cleanName: diskDemo.cleanName,
    run: diskDemo.run, rev: diskDemo.rev, lastClean: diskDemo.lastClean ? clone(diskDemo.lastClean) : null
  }
}

// ------------------------------------------------------------------ demo hardware model

function buildHwDemo() {
  const rnd = rng(4242)
  const hist = { cpuUsage: [], cpuClock: [], gpuUsage: [], gpuClock: [], memUsage: [], netDown: [] }
  for (let i = 0; i < 60; i++) {
    hist.cpuUsage.push(round1(19 + 11 * Math.sin(i / 5) + rnd() * 7))
    hist.cpuClock.push(Math.round(4680 + 190 * Math.sin(i / 7) + rnd() * 60))
    hist.gpuUsage.push(round1(5 + 3 * Math.sin(i / 6) + rnd() * 2.5))
    hist.gpuClock.push(Math.round(2505 + 15 * Math.sin(i / 9)))
    hist.memUsage.push(round1(66.5 + 1.5 * Math.sin(i / 8) + rnd() * 0.8))
    hist.netDown.push(Math.round(620000 + 520000 * Math.abs(Math.sin(i / 4)) + rnd() * 420000))
  }
  const coreLoads = [], corePeaks = []
  for (let i = 0; i < 24; i++) {
    const v = Math.round(6 + rnd() * 24)
    coreLoads.push(v)
    corePeaks.push(Math.min(100, Math.round(v + 28 + rnd() * 32)))
  }
  return {
    ts: Date.now(),
    staticReady: true,
    motherboard: 'ASUS ROG STRIX B760-F GAMING WIFI',
    os: 'Windows 11 专业版 23H2 (22631.4460)',
    uptime: 3 * 86400 + 5 * 3600 + 1274,
    processes: 248, osThreads: 3412, handles: 118420,
    cpu: {
      name: '13th Gen Intel(R) Core(TM) i7-13700K', cores: 16, threads: 24, baseMhz: 3400,
      currentMhz: 4760, peakMhz: 5288, perfPct: 140, usagePct: 23.4, tempC: 46.2, hasTemp: true
    },
    coreLoads, corePeaks,
    gpus: [
      {
        name: 'NVIDIA GeForce RTX 4070 SUPER', driverVersion: '560.94', pState: 'P8', isNvidia: true, isVirtual: false, hasLiveClocks: true,
        coreMhz: 2520, maxCoreMhz: 2685, memMhz: 10501, maxMemMhz: 10501, smMhz: 2520,
        usagePct: 7.2, memUsagePct: 18.4, tempC: 41, hasTemp: true, powerW: 28.5, powerLimitW: 220, hasPower: true,
        fanPct: 30, hasFan: true, fanRpm: 1180, hasFanRpm: true, fanCount: 2,
        vramUsed: Math.round(2.2 * GB), vramTotal: Math.round(12 * GB), peakCoreMhz: 2790,
        driver: { vendorKey: 'nvidia', vendorName: 'NVIDIA', url: 'https://www.nvidia.cn/geforce/drivers/', supported: true }
      },
      {
        name: 'AMD Radeon(TM) Graphics', driverVersion: '31.0.22041.1001', pState: '', isNvidia: false, isVirtual: false, hasLiveClocks: false,
        coreMhz: 0, maxCoreMhz: 0, memMhz: 0, maxMemMhz: 0, smMhz: 0,
        usagePct: 0, memUsagePct: 9.2, tempC: 0, hasTemp: false, powerW: 0, powerLimitW: 0, hasPower: false,
        fanPct: 0, hasFan: false, fanRpm: 0, hasFanRpm: false, fanCount: 0,
        vramUsed: Math.round(0.4 * GB), vramTotal: Math.round(0.5 * GB), peakCoreMhz: 0,
        driver: { vendorKey: 'amd', vendorName: 'AMD', url: 'https://www.amd.com/zh-hans/support', supported: true }
      }
    ],
    ram: {
      summary: '16 GB · 双通道 · DDR4-3600 · 2 / 2 插槽已使用',
      modules: [
        { manufacturer: 'Kingston', part: 'KF3200C16D4/8G', speedMhz: 3600, capacity: 8 * GB },
        { manufacturer: 'Kingston', part: 'KF3200C16D4/8G', speedMhz: 3600, capacity: 8 * GB }
      ]
    },
    disk: { model: 'Samsung SSD 990 PRO 1TB · WD Blue SN570 500GB', readBps: 3 * MB, writeBps: 1.4 * MB, activePct: 2, drives: [] },
    net: { nic: 'Intel(R) Wi-Fi 6E AX211 160MHz', downBps: 820000, upBps: 96000 },
    battery: {
      hasBattery: true, percent: 86, isPluggedIn: true, isCharging: false, isDischarging: false,
      statusText: '已接通电源，未充电', powerStatusText: '接通电源', deviceName: 'OEM 标准电池 (Simplo)',
      chemistry: 'Li-ion', designMwh: 62000, fullMwh: 57340, currentMwh: 49300, cycleCount: 184, voltage: 12.42,
      chargeW: 0, dischargeW: 0, hasChargeRate: false, hasDischargeRate: false, timeRemaining: null, timeToFull: null,
      hasHealth: true, healthPct: 92.5, chargeRatio: 0.86
    },
    fans: [
      { name: 'CPU 风扇', rpm: 1460, hasRpm: true, activeCooling: true, dutyPct: 38, tempC: 46, source: 'EC' },
      { name: '系统风扇 1', rpm: 1120, hasRpm: true, activeCooling: false, dutyPct: 30, tempC: 36, source: 'Win32_Fan' }
    ],
    history: hist
  }
}

function pickCpuCompute(hw, dt) {
  // Keep the demo numbers inside believable ranges while they drift.
  hw.cpu.usagePct = round1(clamp(hw.cpu.usagePct + (Math.random() - 0.5) * 9 + (23.4 - hw.cpu.usagePct) * 0.08, 3, 88))
  hw.cpu.currentMhz = Math.round(clamp(hw.cpu.currentMhz + (Math.random() - 0.5) * 90 + (4760 - hw.cpu.currentMhz) * 0.1, 3600, 5250))
  if (hw.cpu.currentMhz > hw.cpu.peakMhz) hw.cpu.peakMhz = hw.cpu.currentMhz
  hw.cpu.perfPct = Math.round(hw.cpu.currentMhz / hw.cpu.baseMhz * 100)
  hw.cpu.tempC = round1(clamp(hw.cpu.tempC + (Math.random() - 0.5) * 0.9 + (44 + hw.cpu.usagePct * 0.12 - hw.cpu.tempC) * 0.1, 36, 86))
  for (let i = 0; i < hw.coreLoads.length; i++) {
    const v = clamp(hw.coreLoads[i] + (Math.random() - 0.5) * 12 + (22 - hw.coreLoads[i]) * 0.06, 1, 100)
    hw.coreLoads[i] = Math.round(v)
    if (v > hw.corePeaks[i]) hw.corePeaks[i] = Math.round(v)
    else hw.corePeaks[i] = Math.max(hw.coreLoads[i], Math.round(hw.corePeaks[i] * 0.9985))
  }
  const g = hw.gpus[0]
  g.usagePct = round1(clamp(g.usagePct + (Math.random() - 0.5) * 3 + (7.2 - g.usagePct) * 0.12, 1, 40))
  g.powerW = round1(clamp(g.powerW + (Math.random() - 0.5) * 4 + (26 + g.usagePct * 0.9 - g.powerW) * 0.1, 14, 120))
  g.tempC = Math.round(clamp(g.tempC + (Math.random() - 0.5) * 0.7 + (40 + g.usagePct * 0.2 - g.tempC) * 0.08, 34, 72))
  g.coreMhz = g.usagePct > 18 ? 2685 : (g.usagePct > 9 ? 2550 : 2520)
  g.fanPct = Math.round(clamp(30 + (g.tempC - 41) * 1.4, 28, 70))
  g.fanRpm = Math.round(g.fanPct * 39 + 10)
  hw.fans[0].rpm = Math.round(clamp(1460 + (Math.random() - 0.5) * 50 + (hw.cpu.usagePct - 23) * 14, 900, 4200))
  hw.fans[0].dutyPct = Math.round(clamp(38 + (hw.cpu.tempC - 46) * 0.9, 28, 90))
  hw.fans[0].tempC = Math.round(hw.cpu.tempC)
  hw.fans[1].rpm = Math.round(clamp(1120 + (Math.random() - 0.5) * 30, 800, 2600))
  hw.fans[1].dutyPct = Math.round(clamp(30 + (hw.cpu.tempC - 46) * 0.6, 24, 80))
  hw.fans[1].tempC = Math.round(36 + (hw.cpu.tempC - 46) * 0.3)
  hw.disk.readBps = Math.round(clamp(3 * MB + (Math.random() - 0.5) * 10 * MB, 0, 300 * MB))
  hw.disk.writeBps = Math.round(clamp(1.4 * MB + (Math.random() - 0.5) * 6 * MB, 0, 150 * MB))
  hw.disk.activePct = Math.round(clamp(2 + hw.disk.readBps / (6 * MB) + Math.random() * 2, 0, 100))
  hw.net.downBps = Math.round(clamp(hw.net.downBps + (Math.random() - 0.5) * 1100000 + (0.9 * MB - hw.net.downBps) * 0.12, 12000, 9 * MB))
  hw.net.upBps = Math.round(clamp(hw.net.upBps + (Math.random() - 0.5) * 140000 + (110000 - hw.net.upBps) * 0.12, 2000, 2 * MB))
  const h = hw.history
  h.cpuUsage.push(hw.cpu.usagePct); h.cpuUsage.shift()
  h.cpuClock.push(hw.cpu.currentMhz); h.cpuClock.shift()
  h.gpuUsage.push(g.usagePct); h.gpuUsage.shift()
  h.gpuClock.push(g.coreMhz); h.gpuClock.shift()
  h.netDown.push(hw.net.downBps); h.netDown.shift()
  hw.uptime += dt
  hw.ts = Date.now()
  return hw
}

// ------------------------------------------------------------------ demo state

// Demo theme: ?theme=light|dark, ?accent=RRGGBB and optionally ?wall=RRGGBB,RRGGBB,... (up to
// five wallpaper colours) with ?wbase=RRGGBB / ?wbg=RRGGBB. Without ?accent a wallpaper demo
// reports a neutral black system accent, exactly like this machine, so the palette falls back
// to the wallpaper's own most vivid colour.
function readThemeFromUrl() {
  const q = new URLSearchParams(location.search)
  const light = q.get('theme') === 'light'
  const raw = String(q.get('accent') || '').replace(/[^0-9a-fA-F]/g, '').slice(0, 6)
  const hex6 = (name) => {
    const v = String(q.get(name) || '').replace(/[^0-9a-fA-F]/g, '').slice(0, 6)
    return v.length === 6 ? '#' + v.toUpperCase() : ''
  }
  const wallColors = String(q.get('wall') || '').split(',')
    .map((s) => s.replace(/[^0-9a-fA-F]/g, ''))
    .filter((s) => s.length === 6)
    .map((s) => '#' + s.toUpperCase())
    .slice(0, 5)
  const wall = wallColors.length
    ? { fromWall: true, base: hex6('wbase') || '#1C1E20', bg: hex6('wbg') || '#0F1011', colors: wallColors }
    : null
  const accent = raw.length === 6 ? '#' + raw.toUpperCase() : (wall ? '#000000' : (light ? '#E07A2E' : '#4A7AFF'))
  return { light, accent, fromSystem: !!(q.get('theme') || raw || wall), wall }
}

const demo = {
  version: '5.2.0',
  page: 'memory',
  isAdmin: true,
  deep: false,
  rememberAdmin: false,
  autoStart: false,
  startupPath: 'C:\\Program Files\\SlimeChiChiChi\\史莱姆吃吃吃.exe',
  startupCommand: '"C:\\Program Files\\SlimeChiChiChi\\史莱姆吃吃吃.exe" --autostart',
  shutdownPresets: [15, 30, 60, 120, 240],
  shutdownMin: 1,
  shutdownMax: 1440,
  sysTheme: readThemeFromUrl(),
  snapshot: snapshotOf(Math.round(10.8 * GB), 16 * GB),
  hw: { cpu: 23, gpu: 7, clock: 3890, hasGpu: true },
  history: [],
  lastResult: null,
  shutdown: { active: false, deadlineUtc: null, minutes: 25 },
  toasts: [],
  noBattery: false
}
if (typeof location !== 'undefined') demo.noBattery = new URLSearchParams(location.search).get('demo') === 'nobattery'

let hwDemo = buildHwDemo()
if (demo.noBattery) hwDemo.battery.hasBattery = false
hwDemo.disk.drives = clone(diskDemo.drives)
hwDemo.mem = clone(demo.snapshot)
if (typeof location !== 'undefined' && new URLSearchParams(location.search).get('demo') === 'nofan') {
  hwDemo.fans = []
  for (const g of hwDemo.gpus) { g.hasFan = false; g.hasFanRpm = false; g.fanRpm = 0; g.fanPct = 0 }
}

function hwFullPayload() {
  hwDemo.mem = clone(demo.snapshot)
  hwDemo.disk.drives = clone(diskDemo.drives)
  hwDemo.history.memUsage.push(round1(hwDemo.mem.ratio * 100))
  hwDemo.history.memUsage.shift()
  return clone(hwDemo)
}

function seedHistory() {
  const now = Date.now()
  const mk = (minsAgo, deep, before, delta, trimmed, procs, secs) => ({
    ts: now - minsAgo * 60000, deep, before, after: before + delta, delta, trimmed, processes: procs, seconds: secs
  })
  demo.history = [
    mk(38, false, Math.round(4.9 * GB), Math.round(0.62 * GB), Math.round(1.12 * GB), 46, 1.8),
    mk(180, true, Math.round(5.1 * GB), Math.round(0.48 * GB), Math.round(0.93 * GB), 87, 4.1),
    mk(1500, false, Math.round(6.2 * GB), Math.round(-0.08 * GB), Math.round(0.74 * GB), 41, 2.2)
  ]
}

let demoTo = () => {}

function demoCall(cmd, args) {
  args = args || {}
  return new Promise((resolve, reject) => {
    const later = (fn, ms) => setTimeout(fn, ms || 30)
    switch (cmd) {
      case 'ready': {
        if (!demo.history.length) seedHistory()
        const q = new URLSearchParams(location.search)
        const out = clone(demo)
        out.sysTheme = readThemeFromUrl()
        out.hwFull = hwFullPayload()
        out.disk = diskStateData()
        if (q.get('page')) out.page = q.get('page')
        if (q.get('demo') === 'user') { out.isAdmin = false; out.deep = false }
        if (q.get('demo') === 'deep') { out.deep = true; out.rememberAdmin = true }
        if (q.get('demo') === 'result') {
          out.lastResult = {
            success: true, deep: true, simulated: true, error: '', availDelta: Math.round(0.62 * GB), trimmed: Math.round(1.12 * GB),
            processes: 46, failed: 3, seconds: 1.8,
            steps: [
              { name: '整理应用工作集', detail: '已整理 46 个进程，工作集减少 1.1 GB', ok: true },
              { name: '清理系统缓存', detail: '已将闲置系统缓存还给 Windows', ok: true },
              { name: '刷新修改页', detail: '已清空待机列表', ok: true }
            ]
          }
        }
        later(() => resolve(out), 120)
        break
      }
      case 'nav':
        demo.page = args.page
        later(() => resolve(null))
        break
      case 'setDeep':
        demo.deep = !!args.value
        later(() => resolve({ deep: demo.deep }))
        break
      case 'toggleRememberAdmin': {
        demo.rememberAdmin = !demo.rememberAdmin
        const message = demo.rememberAdmin
          ? '管理员模式已记住，下次打开会自动以管理员身份运行。'
          : '已关闭自动管理员启动；本次会话仍为管理员。'
        later(() => resolve({ rememberAdmin: demo.rememberAdmin, message, error: '' }), 120)
        break
      }
      case 'optimize': {
        later(() => {
          const total = demo.snapshot.total
          const before = demo.snapshot.avail
          const delta = Math.round((0.28 + Math.random() * 0.34) * GB)
          const after = Math.min(total - Math.round(2 * GB), before + delta)
          const procs = 38 + Math.floor(Math.random() * 16)
          const trimmed = Math.round(delta * 1.7)
          const snapshot = Object.assign({}, demo.snapshot, { avail: after, used: total - after, ratio: (total - after) / total })
          snapshot.cache = Math.round(3.2 * GB)
          const result = {
            success: true, deep: !!args.deep, simulated: true, error: '',
            availDelta: after - before, trimmed, processes: procs, failed: 3, seconds: 1.7,
            steps: [
              { name: '整理应用工作集', detail: '已整理 ' + procs + ' 个进程', ok: true },
              { name: '清理系统缓存', detail: '已将闲置缓存还给 Windows', ok: true }
            ]
          }
          const entry = { ts: Date.now(), deep: !!args.deep, before, after, delta: after - before, trimmed, processes: procs, seconds: result.seconds }
          demo.snapshot = snapshot
          demo.lastResult = result
          demo.history.unshift(entry)
          if (demo.history.length > 20) demo.history.length = 20
          resolve({ result, history: clone(demo.history), snapshot: clone(snapshot), hw: demo.hw })
        }, 1500)
        break
      }
      case 'minimize':
      case 'drag':
        later(() => resolve(null))
        break
      case 'close':
        later(() => resolve(null))
        break
      case 'elevate':
        later(() => reject(new Error('浏览器预览模式无法提权')), 60)
        break

      // ---------------------------------------------------------- disk
      case 'diskState':
        later(() => resolve(diskStateData()), 20)
        break
      case 'diskScan': {
        if (diskDemo.scanning) { later(() => reject(new Error('正在扫描中，请稍候。'))); break }
        if (diskDemo.cleaning) { later(() => reject(new Error('正在清理中，请稍候。'))); break }
        const run = ++diskDemo.run
        diskDemo.scanning = true
        diskDemo.scanCancel = false
        diskDemo.hasScanned = false
        diskDemo.lastClean = null
        diskDemo.scanStep = 0
        diskDemo.scanTotal = diskDemo.cats.length
        diskDemo.scanName = ''
        for (const c of diskDemo.cats) {
          c.scanCompleted = false
          c.scanning = false
          for (const it of c.items) it.sel = false
        }
        let found = 0
        demoTo('diskProgress', { run, begin: true, phase: 'scan', step: 0, total: diskDemo.cats.length, name: '' })
        const finishScan = (cancelled) => {
          diskDemo.scanning = false
          for (const c of diskDemo.cats) c.scanning = false
          if (!cancelled) { diskDemo.hasScanned = true; diskDemo.rev++; diskDemo.scanName = '' }
          resolve({ run, cancelled, disk: diskStateData() })
        }
        let i = 0
        const stepScan = () => {
          if (diskDemo.scanCancel || run !== diskDemo.run) { finishScan(true); return }
          if (i >= diskDemo.cats.length) { finishScan(false); return }
          const c = diskDemo.cats[i]
          c.scanning = true
          diskDemo.scanName = c.def.name
          demoTo('diskProgress', { run, phase: 'scan', step: i, total: diskDemo.cats.length, name: c.def.name, foundBytes: found })
          setTimeout(() => {
            if (diskDemo.scanCancel || run !== diskDemo.run) { finishScan(true); return }
            c.scanning = false
            c.scanCompleted = true
            for (const it of c.items) {
              it.sel = !!c.def.defaultChecked
              found += it.size
            }
            i++
            diskDemo.scanStep = i
            demoTo('diskProgress', { run, phase: 'scan', step: i, total: diskDemo.cats.length, name: c.def.name, foundBytes: found })
            stepScan()
          }, 100 + Math.floor(Math.random() * 80))
        }
        setTimeout(stepScan, 120)
        break
      }
      case 'diskItems': {
        const c = findCat(args.catId)
        if (!c) { later(() => reject(new Error('未找到清理类别。'))); break }
        if (diskDemo.scanning || diskDemo.cleaning) { later(() => reject(new Error('正在处理中，请稍候再查看。'))); break }
        const sort = args.sort === 'date' ? 'date' : args.sort === 'name' ? 'name' : 'size'
        c.items.sort((a, b) => sort === 'date' ? b.date - a.date : sort === 'name' ? a.name.localeCompare(b.name, 'zh-Hans-CN') : b.size - a.size)
        const n = Math.min(Math.max(1, Number(args.limit) || 300), c.items.length)
        const items = c.items.slice(0, n).map((it, idx) => ({
          i: idx, name: it.name, hint: it.hint, ext: it.ext, size: it.size, date: it.date, sel: it.sel, virtual: it.virtual, path: it.path
        }))
        later(() => resolve({ id: c.def.id, total: c.items.length, rev: diskDemo.rev, sort, items }), 40)
        break
      }
      case 'diskSelect': {
        if (diskDemo.scanning || diskDemo.cleaning) { later(() => reject(new Error('正在处理中，请稍候。'))); break }
        const c = findCat(args.catId)
        if (!c) { later(() => reject(new Error('未找到清理类别。'))); break }
        if (!c.scanCompleted) { later(() => reject(new Error('该类别尚未扫描完成。'))); break }
        for (const it of c.items) it.sel = !!args.selected
        later(() => resolve(diskStateData()), 15)
        break
      }
      case 'diskSelectAll': {
        if (diskDemo.scanning || diskDemo.cleaning) { later(() => reject(new Error('正在处理中，请稍候。'))); break }
        if (!diskDemo.hasScanned) { later(() => reject(new Error('请先扫描，再勾选内容。'))); break }
        const mode = String(args.mode || '')
        for (const c of diskDemo.cats) {
          if (!c.scanCompleted) continue
          const v = mode === 'all' ? true : mode === 'none' ? false : !!c.def.defaultChecked
          for (const it of c.items) it.sel = v
        }
        later(() => resolve(diskStateData()), 15)
        break
      }
      case 'diskToggleItem': {
        if (diskDemo.scanning || diskDemo.cleaning) { later(() => reject(new Error('正在处理中，请稍候。'))); break }
        const c = findCat(args.catId)
        if (!c) { later(() => reject(new Error('未找到清理类别。'))); break }
        const idx = Number(args.index)
        if (!(idx >= 0 && idx < c.items.length)) { later(() => reject(new Error('该文件已不在列表中，请刷新。'))); break }
        c.items[idx].sel = !!args.selected
        later(() => resolve(diskStateData()), 15)
        break
      }
      case 'diskClean': {
        if (diskDemo.scanning) { later(() => reject(new Error('正在扫描中，请稍候。'))); break }
        if (diskDemo.cleaning) { later(() => reject(new Error('正在清理中，请稍候。'))); break }
        if (!diskDemo.hasScanned) { later(() => reject(new Error('请先扫描，再清理勾选的内容。'))); break }
        const queue = []
        for (const c of diskDemo.cats) {
          if (!c.scanCompleted) continue
          for (const it of c.items) if (it.sel) queue.push({ c, it })
        }
        if (!queue.length) { later(() => reject(new Error('还没有勾选要清理的内容。'))); break }
        const run = ++diskDemo.run
        const started = Date.now()
        diskDemo.cleaning = true
        diskDemo.cleanCancel = false
        diskDemo.cleanStep = 0
        diskDemo.cleanTotal = queue.length
        diskDemo.cleanName = ''
        demoTo('diskProgress', { run, begin: true, phase: 'clean', step: 0, total: queue.length, name: '' })
        let pos = 0, freed = 0, deleted = 0, emptied = false
        const finishClean = (cancelled) => {
          diskDemo.cleaning = false
          diskDemo.rev++
          diskDemo.cleanStep = 0
          diskDemo.cleanTotal = 0
          diskDemo.cleanName = ''
          diskDemo.lastClean = { deleted, skipped: 0, freed, emptiedRecycleBin: emptied, seconds: Math.round((Date.now() - started) / 10) / 100, errors: [] }
          resolve({ run, cancelled, result: clone(diskDemo.lastClean), disk: diskStateData() })
        }
        const stepClean = () => {
          if (diskDemo.cleanCancel || run !== diskDemo.run) { finishClean(true); return }
          if (pos >= queue.length) { finishClean(false); return }
          const q = queue[pos]
          setTimeout(() => {
            if (diskDemo.cleanCancel || run !== diskDemo.run) { finishClean(true); return }
            const idx = q.c.items.indexOf(q.it)
            if (idx >= 0) {
              q.c.items.splice(idx, 1)
              if (q.it.virtual) emptied = true
              freed += q.it.size
              deleted++
            }
            pos++
            diskDemo.cleanStep = pos
            diskDemo.cleanName = q.it.name
            demoTo('diskProgress', { run, phase: 'clean', step: pos, total: queue.length, name: q.it.name })
            stepClean()
          }, 120 + Math.floor(Math.random() * 90))
        }
        setTimeout(stepClean, 100)
        break
      }
      case 'diskCancel':
        diskDemo.scanCancel = true
        diskDemo.cleanCancel = true
        later(() => resolve(null), 10)
        break
      case 'diskOpen': {
        const path = String(args.path || '')
        let known = path === 'shell:RecycleBinFolder'
        if (!known) for (const c of diskDemo.cats) for (const it of c.items) if (it.path === path) known = true
        if (!path) later(() => reject(new Error('找不到要打开的位置。')))
        else if (!known) later(() => reject(new Error('只能打开本次扫描到的文件或回收站。')))
        else later(() => resolve(null), 20) // browser preview: never launches Explorer
        break
      }

      // ---------------------------------------------------------- hardware
      case 'hwFull':
        later(() => resolve(hwFullPayload()), 30)
        break
      case 'copyReport': {
        const chars = 1200 + Math.floor(Math.random() * 300)
        later(() => resolve({ chars, message: '已复制硬件配置与当前频率快照到剪贴板。' }), 60)
        break
      }

      // ---------------------------------------------------------- system tools
      case 'setAutoStart': {
        const enabled = !!args.enabled
        demo.autoStart = enabled
        const message = enabled ? '已开启开机自启动，登录 Windows 后将自动启动。' : '已关闭开机自启动。'
        later(() => resolve({ autoStart: enabled, message, error: '' }), 180)
        break
      }
      case 'scheduleShutdown': {
        const minutes = Math.round(Number(args.minutes) || 0)
        if (!(minutes >= demo.shutdownMin && minutes <= demo.shutdownMax)) {
          later(() => resolve({ shutdown: clone(demo.shutdown), message: '', error: '请输入 ' + demo.shutdownMin + '–' + demo.shutdownMax + ' 之间的整数分钟。' }), 80)
          break
        }
        demo.shutdown = { active: true, deadlineUtc: Date.now() + minutes * 60000, minutes }
        later(() => resolve({ shutdown: clone(demo.shutdown), message: '已设置 ' + minutes + ' 分钟后关机，可在本页随时取消。', error: '' }), 160)
        break
      }
      case 'cancelShutdown':
        demo.shutdown = { active: false, deadlineUtc: null, minutes: 25 }
        later(() => resolve({ shutdown: clone(demo.shutdown), message: '已取消定时关机，电脑将保持开机。', error: '' }), 160)
        break
      case 'openDriver': {
        const idx = Number(args.gpuIndex) || 0
        const g = hwDemo.gpus[idx] || hwDemo.gpus[0]
        if (!g) { later(() => resolve({ opened: false, vendorName: '', url: '', message: '', error: '尚未检测到显卡，请稍后再试。' }), 80); break }
        const d = g.driver || {}
        if (!d.supported) { later(() => resolve({ opened: false, vendorName: d.vendorName || '', url: '', message: '', error: '未识别到可匹配的显卡厂商，未打开网页。' }), 80); break }
        // Browser preview: report success without opening a real browser window.
        later(() => resolve({ opened: true, vendorName: d.vendorName, url: d.url, message: '已在默认浏览器打开 ' + d.vendorName + ' 官方驱动页面。', error: '' }), 80)
        break
      }
      default:
        later(() => reject(new Error('未知命令：' + cmd)))
    }
  })
}

const listeners = {}
const pending = new Map()
let seq = 1

if (wv) {
  wv.addEventListener('message', (e) => {
    let msg = e.data
    if (typeof msg === 'string') {
      try { msg = JSON.parse(msg) } catch (err) { return }
    }
    if (!msg || typeof msg !== 'object') return
    if (msg.id != null) {
      const p = pending.get(msg.id)
      if (!p) return
      pending.delete(msg.id)
      if (msg.ok === false) p.reject(new Error(msg.error || '操作失败'))
      else p.resolve(msg.data)
      return
    }
    if (msg.evt) {
      const list = listeners[msg.evt]
      if (list) for (const fn of list) { try { fn(msg.data) } catch (err) { console.error(err) } }
    }
  })
}

demoTo = (evt, data) => {
  const list = listeners[evt]
  if (list) for (const fn of list) { try { fn(data) } catch (err) { console.error(err) } }
}

// In the browser demo the memory and hardware numbers drift once per second so the gauges
// look alive. The packaged app uses the real host timer instead.
if (!wv && typeof window !== 'undefined') {
  initDiskDemo()
  let lastHwTick = Date.now()
  const demoInterval = setInterval(() => {
    const s = demo.snapshot
    const nextUsed = Math.max(Math.round(6 * GB), Math.min(Math.round(14 * GB), s.used + Math.round((Math.random() - 0.5) * 0.16 * GB)))
    demo.snapshot = Object.assign({}, s, { used: nextUsed, avail: s.total - nextUsed, ratio: nextUsed / s.total })
    demoTo('snapshot', clone(demo.snapshot))
    if (!listeners.hwFull || !listeners.hwFull.length) return // do not simulate readings nobody is listening to
    const now = Date.now()
    pickCpuCompute(hwDemo, Math.max(0, Math.round((now - lastHwTick) / 1000)))
    lastHwTick = now
    demo.hw = { cpu: hwDemo.cpu.usagePct, gpu: hwDemo.gpus[0].usagePct, clock: hwDemo.cpu.currentMhz, hasGpu: true }
    demoTo('hwFull', hwFullPayload())
  }, 1000)
  if (demoInterval && demoInterval.unref) demoInterval.unref()
}

export function call(cmd, args) {
  if (!wv) return demoCall(cmd, args)
  return new Promise((resolve, reject) => {
    const id = seq++
    const timer = setTimeout(() => {
      if (pending.has(id)) { pending.delete(id); reject(new Error('操作超时，请重试')) }
    }, 120000)
    pending.set(id, {
      resolve: (v) => { clearTimeout(timer); resolve(v) },
      reject: (e) => { clearTimeout(timer); reject(e) }
    })
    wv.postMessage(JSON.stringify({ id, cmd, args: args || {} }))
  })
}

export function on(evt, fn) {
  (listeners[evt] = listeners[evt] || []).push(fn)
  return () => {
    const list = listeners[evt]
    if (!list) return
    const i = list.indexOf(fn)
    if (i >= 0) list.splice(i, 1)
  }
}
