<script setup>
import { computed, onActivated, onBeforeUnmount, ref, watch } from 'vue'
import { GlassCard, GlassButton } from '@thegw/liquidglass-vue'
import Icon from '../components/Icon.vue'
import { state, refreshHwFull, copyHwReport } from '../store'
import { fmtBytes, fmtSpeed, fmtUptime, fmtPct } from '../format'

// ---------------------------------------------------------------- data
const hw = computed(() => state.hwFull || {})
const cpu = computed(() => hw.value.cpu || { name: '', cores: 0, threads: 0, baseMhz: 0, currentMhz: 0, peakMhz: 0, perfPct: 0, usagePct: 0, tempC: 0, hasTemp: false })
const gpus = computed(() => (Array.isArray(hw.value.gpus) ? hw.value.gpus : []))
const gpuIndex = ref(0)
watch(gpus, (list) => { if (gpuIndex.value >= list.length) gpuIndex.value = 0 })
const gpu = computed(() => gpus.value[gpuIndex.value] || null)
const mem = computed(() => hw.value.mem || null)
const ram = computed(() => hw.value.ram || { summary: '', modules: [] })
const stor = computed(() => hw.value.disk || { model: '', readBps: 0, writeBps: 0, activePct: 0, drives: [] })
const net = computed(() => hw.value.net || { nic: '', downBps: 0, upBps: 0 })
const battery = computed(() => hw.value.battery || { hasBattery: false })
const fans = computed(() => (Array.isArray(hw.value.fans) ? hw.value.fans : []))
const hist = computed(() => hw.value.history || {})
const uptimeText = computed(() => fmtUptime(hw.value.uptime || 0))
const cores = computed(() => (Array.isArray(hw.value.coreLoads) ? hw.value.coreLoads : []))
const corePeaks = computed(() => (Array.isArray(hw.value.corePeaks) ? hw.value.corePeaks : []))

// ---------------------------------------------------------------- geometry dead bands
// Live pushes arrive only when a reading moves, but a bar or ring with a CSS transition that
// follows every push keeps the glass engine re-sampling nonstop. Geometry therefore follows
// quantised values with a wide dead band (10% steps, >= 0.2 change), while the text stays live.
const clamp01 = (v) => Math.min(1, Math.max(0, Number(v) || 0))
const cpuUsage = computed(() => clamp01((cpu.value.usagePct || 0) / 100))
const gpuUsage = computed(() => clamp01(gpu.value ? (gpu.value.usagePct || 0) / 100 : 0))
const memRatio = computed(() => clamp01(mem.value ? mem.value.ratio : 0))
const shown = ref({ cpu: 0, gpu: 0, mem: 0 })
watch([cpuUsage, gpuUsage, memRatio], ([c, g, m]) => {
  const s = shown.value
  const qc = Math.round(c * 10) / 10
  const qg = Math.round(g * 10) / 10
  const qm = Math.round(m * 100) / 100
  const nc = Math.abs(qc - s.cpu) >= 0.2 ? qc : s.cpu
  const ng = Math.abs(qg - s.gpu) >= 0.2 ? qg : s.gpu
  const nm = Math.abs(m - s.mem) >= 0.03 ? qm : s.mem
  if (nc !== s.cpu || ng !== s.gpu || nm !== s.mem) shown.value = { cpu: nc, gpu: ng, mem: nm }
}, { immediate: true })

const RING_R = 34
const RING_C = 2 * Math.PI * RING_R
const cpuDash = computed(() => RING_C * (1 - shown.value.cpu))
const gpuDash = computed(() => RING_C * (1 - shown.value.gpu))
const memBarPct = computed(() => Math.round(shown.value.mem * 100) + '%')

// ---------------------------------------------------------------- formatting
const cpuGhz = computed(() => {
  const m = Number(cpu.value.currentMhz) || 0
  return m > 0 ? (m / 1000).toFixed(2) : '--'
})
const gpuClock = computed(() => {
  const g = gpu.value
  if (!g) return '--'
  if (g.hasLiveClocks && g.coreMhz > 0) return (g.coreMhz / 1000).toFixed(2)
  return ''
})
const gpuClockUnit = computed(() => (gpuClock.value ? 'GHz' : ''))
const gpuClockCaption = computed(() => {
  const g = gpu.value
  if (!g) return '核心频率'
  return gpuClock.value ? '核心频率 · 实时' : '核心频率 · 动态调频'
})
const gpuMemText = computed(() => {
  const g = gpu.value
  if (!g) return ''
  const peak = g.peakCoreMhz > 0 ? ' · 会话峰值 ' + (g.peakCoreMhz / 1000).toFixed(2) + ' GHz' : ''
  if (g.hasLiveClocks && g.memMhz > 0) {
    return '显存 ' + Math.round(g.memMhz) + ' MHz' + (g.maxMemMhz > 0 ? ' / ' + Math.round(g.maxMemMhz) + ' MHz' : '') + peak
  }
  return '显存频率由驱动动态调节' + peak
})

function tempTone(t) {
  const v = Number(t) || 0
  return v >= 85 ? 'hot' : v >= 70 ? 'warm' : 'cool'
}
const cpuTempClass = computed(() => tempTone(cpu.value.tempC))

const cpuChips = computed(() => {
  const c = cpu.value
  const out = []
  if (c.baseMhz > 0) out.push({ k: '基准', v: (c.baseMhz / 1000).toFixed(1) + ' GHz' })
  if (c.peakMhz > 0) out.push({ k: '峰值', v: (c.peakMhz / 1000).toFixed(2) + ' GHz' })
  if (c.perfPct > 0) out.push({ k: '相对基准', v: Math.round(c.perfPct) + '%' })
  if (c.hasTemp) out.push({ k: '温度', v: Math.round(c.tempC) + '°C', tone: cpuTempClass.value })
  return out
})

// Temperature, power, VRAM and fan tiles of the selected GPU. GPU fan readings fall back to
// the first system fan that reports an RPM when the driver does not expose one.
const gpuFanFallback = computed(() => fans.value.find((f) => f.hasRpm && f.rpm > 0) || fans.value[0] || null)
const gpuTiles = computed(() => {
  const g = gpu.value
  if (!g) return []
  let fan = '—'
  let fanCap = '风扇'
  if (g.hasFanRpm && g.fanRpm > 0) { fan = Math.round(g.fanRpm) + ' RPM'; fanCap = '显卡风扇' }
  else if (g.hasFan) { fan = Math.round(g.fanPct || 0) + '%'; fanCap = '显卡风扇' }
  else if (gpuFanFallback.value && gpuFanFallback.value.hasRpm && gpuFanFallback.value.rpm > 0) {
    fan = Math.round(gpuFanFallback.value.rpm) + ' RPM'
    fanCap = '系统风扇'
  }
  const vram = g.vramTotal > 0 ? fmtBytes(g.vramUsed, 1) : '—'
  return [
    { k: '温度', v: g.hasTemp ? Math.round(g.tempC) + '°C' : '—', tone: g.hasTemp ? tempTone(g.tempC) : '', cap: '核心温度' },
    { k: '功耗', v: g.hasPower ? (Math.round(g.powerW * 10) / 10) + ' W' : '—', tone: '', cap: g.powerLimitW > 0 ? '上限 ' + Math.round(g.powerLimitW) + ' W' : '整卡功耗' },
    { k: '显存', v: vram, tone: '', cap: g.vramTotal > 0 ? '共 ' + fmtBytes(g.vramTotal, 0) + ' · 占 ' + fmtPct((g.memUsagePct || 0) / 100, 0) : '显存占用' },
    { k: '风扇', v: fan, tone: '', cap: fanCap }
  ]
})

const ramTitle = computed(() => {
  const mods = ram.value.modules || []
  if (!mods.length) return ram.value.summary || ''
  return mods.map((m) => [m.manufacturer, m.capacity ? fmtBytes(m.capacity, 0) : '', m.speedMhz ? m.speedMhz + ' MHz' : '', m.part].filter(Boolean).join(' ')).join('\n')
})

// ---------------------------------------------------------------- sparklines (plain SVG, no transitions)
const SPARK_W = 300
const SPARK_CPU_H = 70
const SPARK_GPU_H = 52
const SPARK_NET_H = 46

function linePath(arr, max, w, h) {
  const a = Array.isArray(arr) ? arr : []
  const n = a.length
  if (n < 2) return ''
  const m = Math.max(1e-6, max)
  const step = w / (n - 1)
  let d = ''
  for (let i = 0; i < n; i++) {
    const y = h - Math.min(1, Math.max(0, (Number(a[i]) || 0) / m)) * h
    d += (i === 0 ? 'M' : 'L') + (i * step).toFixed(1) + ' ' + y.toFixed(1)
  }
  return d
}
function areaPath(arr, max, w, h) {
  const l = linePath(arr, max, w, h)
  return l ? l + 'L' + w + ' ' + h + 'L0 ' + h + 'Z' : ''
}

const clockMax = computed(() => {
  let m = Math.max((Number(cpu.value.baseMhz) || 0) * 1.25, Number(cpu.value.peakMhz) || 0, 1000)
  const a = hist.value.cpuClock || []
  for (const v of a) m = Math.max(m, Number(v) || 0)
  return m * 1.06
})
const cpuUsageArea = computed(() => areaPath(hist.value.cpuUsage, 100, SPARK_W, SPARK_CPU_H))
const cpuUsageLine = computed(() => linePath(hist.value.cpuUsage, 100, SPARK_W, SPARK_CPU_H))
const cpuClockLine = computed(() => linePath(hist.value.cpuClock, clockMax.value, SPARK_W, SPARK_CPU_H))

const gpuClockMax = computed(() => {
  const g = gpu.value
  let m = Math.max(g ? Math.max(Number(g.peakCoreMhz) || 0, Number(g.maxCoreMhz) || 0, Number(g.coreMhz) || 0) : 0, 500)
  if (gpuIndex.value === 0) for (const v of (hist.value.gpuClock || [])) m = Math.max(m, Number(v) || 0)
  return m * 1.06
})
const gpuUsageArea = computed(() => areaPath(hist.value.gpuUsage, 100, SPARK_W, SPARK_GPU_H))
const gpuUsageLine = computed(() => linePath(hist.value.gpuUsage, 100, SPARK_W, SPARK_GPU_H))
const gpuClockLine = computed(() => (gpuIndex.value === 0 ? linePath(hist.value.gpuClock, gpuClockMax.value, SPARK_W, SPARK_GPU_H) : ''))

const netMax = computed(() => {
  let m = 262144
  for (const v of (hist.value.netDown || [])) m = Math.max(m, Number(v) || 0)
  return m * 1.1
})
const netArea = computed(() => areaPath(hist.value.netDown, netMax.value, SPARK_W, SPARK_NET_H))
const netLine = computed(() => linePath(hist.value.netDown, netMax.value, SPARK_W, SPARK_NET_H))

function corePct(v) {
  return Math.min(100, Math.max(0, Math.round(Number(v) || 0))) + '%'
}
function coreTone(v) {
  const n = Number(v) || 0
  return n >= 85 ? 'hot' : n >= 60 ? 'warm' : 'cool'
}
function coreTip(i) {
  const cur = Math.round(Number(cores.value[i]) || 0)
  const peak = Math.round(Number(corePeaks.value[i]) || 0)
  return '核心 ' + i + '：当前 ' + cur + '% · 会话峰值 ' + peak + '%'
}
function drivePct(d) {
  return Math.min(100, Math.max(0, Math.round((Number(d.ratio) || 0) * 100))) + '%'
}

// ---------------------------------------------------------------- misc
const batteryText = computed(() => {
  const b = battery.value
  if (!b.hasBattery) return ''
  if (b.isCharging) return '正在充电' + (b.timeToFull != null ? ' · 约 ' + fmtUptime(b.timeToFull) + ' 充满' : '')
  if (b.isPluggedIn) return b.statusText || '已接通电源'
  if (b.timeRemaining != null) return '预计还可使用 ' + fmtUptime(b.timeRemaining)
  return b.statusText || '正在使用电池'
})
const batteryBarPct = computed(() => {
  const b = battery.value
  const r = b.hasBattery ? clamp01(b.chargeRatio || (b.percent || 0) / 100) : 0
  return Math.round(r * 100) + '%'
})

// "复制配置摘要" briefly turns the Copy icon into a Check (morphicons morph) after a successful copy.
const copied = ref(false)
let copiedTimer = 0
async function onCopyReport() {
  const r = await copyHwReport()
  if (!r || r.error) return
  copied.value = true
  clearTimeout(copiedTimer)
  copiedTimer = setTimeout(() => { copied.value = false }, 1600)
}
onBeforeUnmount(() => clearTimeout(copiedTimer))

onActivated(() => { refreshHwFull() })
</script>

<template>
  <div class="page hw-page">
    <!-- ======================= identity bar ======================= -->
    <GlassCard class="p-card idbar" surface="hybrid" :tint="0.3">
      <div class="id-ico"><Icon name="chip" :size="19" /></div>
      <div class="id-main">
        <div class="id-line1">
          <span class="id-board">{{ hw.motherboard || '主板信息读取中…' }}</span>
          <span class="id-sep">·</span>
          <span class="id-os">{{ hw.os || '操作系统读取中…' }}</span>
        </div>
        <div class="id-line2">已运行 {{ uptimeText }} · 进程 {{ hw.processes != null ? hw.processes : '—' }} · 线程 {{ hw.osThreads != null ? hw.osThreads : '—' }} · 句柄 {{ hw.handles != null ? hw.handles : '—' }}</div>
      </div>
      <GlassButton size="sm" icon-position="start" @click="onCopyReport">
        <template #icon><Icon :name="copied ? 'check' : 'copy'" morph-key="hw-copy" :size="13" :stroke="1.9" /></template>
        复制配置摘要
      </GlassButton>
    </GlassCard>

    <!-- ======================= CPU + GPU ======================= -->
    <div class="mid">
      <!-- CPU -->
      <GlassCard class="p-card cpu" surface="hybrid" :tint="0.3">
        <div class="p-head">
          <span class="p-title"><Icon name="chip" :size="16" />处理器</span>
          <span class="p-note">{{ cpu.cores || '—' }} 核 {{ cpu.threads || '—' }} 线程</span>
        </div>
        <div class="part-name" :title="cpu.name">{{ cpu.name || '正在读取处理器型号…' }}</div>

        <div class="cpu-main">
          <div class="clock-block">
            <div class="clock-line">
              <span class="clock-num">{{ cpuGhz }}</span>
              <span class="clock-unit">GHz</span>
            </div>
            <div class="clock-cap">当前频率 · 使用率 {{ Math.round(cpu.usagePct || 0) }}%</div>
            <div class="clock-sub">实时跟随处理器负载与睿频变化</div>
          </div>
          <div class="gauge">
            <svg viewBox="0 0 84 84" width="84" height="84" aria-hidden="true">
              <defs>
                <linearGradient id="hwCpuRing" x1="0" y1="0" x2="1" y2="1">
                  <stop offset="0" stop-color="#3F72E8" />
                  <stop offset=".55" stop-color="#6E95EE" />
                  <stop offset="1" stop-color="#22B09B" />
                </linearGradient>
              </defs>
              <circle cx="42" cy="42" :r="RING_R" fill="none" stroke="rgba(30,54,110,.15)" stroke-width="8" />
              <circle class="ring-arc" cx="42" cy="42" :r="RING_R" fill="none" stroke="url(#hwCpuRing)" stroke-width="8"
                      stroke-linecap="round" :stroke-dasharray="RING_C" :stroke-dashoffset="cpuDash" transform="rotate(-90 42 42)" />
            </svg>
            <div class="ring-center">
              <b>{{ Math.round(cpu.usagePct || 0) }}%</b>
              <span>使用率</span>
            </div>
          </div>
        </div>

        <div class="chips">
          <span v-for="c in cpuChips" :key="c.k" class="chip" :class="c.tone || ''">{{ c.k }}<b>{{ c.v }}</b></span>
          <span v-if="!cpuChips.length" class="chip muted">等待实时读数…</span>
        </div>

        <div class="spark-wrap">
          <div class="spark-legend">
            <span><i class="lg-dot use"></i>近 60 秒使用率</span>
            <span><i class="lg-dot clk"></i>近 60 秒频率</span>
          </div>
          <svg class="spark" :viewBox="'0 0 ' + SPARK_W + ' ' + SPARK_CPU_H" preserveAspectRatio="none" aria-hidden="true">
            <defs>
              <linearGradient id="hwCpuArea" x1="0" y1="0" x2="0" y2="1">
                <stop offset="0" stop-color="rgba(126,170,255,.42)" />
                <stop offset="1" stop-color="rgba(126,170,255,0)" />
              </linearGradient>
            </defs>
            <path v-if="cpuUsageArea" :d="cpuUsageArea" fill="url(#hwCpuArea)" />
            <path v-if="cpuClockLine" :d="cpuClockLine" fill="none" stroke="#D9A23C" stroke-width="1.6" stroke-linejoin="round" vector-effect="non-scaling-stroke" />
            <path v-if="cpuUsageLine" :d="cpuUsageLine" fill="none" stroke="#4C82F0" stroke-width="1.8" stroke-linejoin="round" vector-effect="non-scaling-stroke" />
          </svg>
        </div>
      </GlassCard>

      <!-- GPU -->
      <GlassCard class="p-card gpu" surface="hybrid" :tint="0.3">
        <div class="p-head">
          <span class="p-title"><Icon name="hardware" :size="16" />显卡</span>
          <div v-if="gpus.length > 1" class="gpu-tabs">
            <GlassButton v-for="(g, i) in gpus" :key="i" class="gpu-tab" :class="{ on: i === gpuIndex }" size="sm" surface="frosted" :tint="0.08" @click="gpuIndex = i">{{ g.isVirtual ? '虚拟' : 'GPU' + (i + 1) }}</GlassButton>
          </div>
          <span v-else-if="gpu && gpu.driverVersion" class="p-note">驱动 {{ gpu.driverVersion }}</span>
        </div>

        <template v-if="gpu">
          <div class="part-name" :title="gpu.name">
            {{ gpu.name || '显卡' }}
            <span v-if="gpu.pState" class="gpu-ps">{{ gpu.pState }}</span>
          </div>

          <div class="gpu-main">
            <div class="clock-block">
              <div class="clock-line">
                <template v-if="gpuClock"><span class="clock-num sm">{{ gpuClock }}</span><span class="clock-unit">GHz</span></template>
                <span v-else class="clock-word">动态调频</span>
              </div>
              <div class="clock-cap">{{ gpuClockCaption }} · 使用率 {{ Math.round(gpu.usagePct || 0) }}%</div>
              <div class="clock-sub">{{ gpuMemText }}</div>
            </div>
            <div class="gauge sm">
              <svg viewBox="0 0 84 84" width="76" height="76" aria-hidden="true">
                <defs>
                  <linearGradient id="hwGpuRing" x1="0" y1="0" x2="1" y2="1">
                    <stop offset="0" stop-color="#7B69E6" />
                    <stop offset=".6" stop-color="#8E7CEC" />
                    <stop offset="1" stop-color="#22B09B" />
                  </linearGradient>
                </defs>
                <circle cx="42" cy="42" :r="RING_R" fill="none" stroke="rgba(30,54,110,.15)" stroke-width="8" />
                <circle class="ring-arc" cx="42" cy="42" :r="RING_R" fill="none" stroke="url(#hwGpuRing)" stroke-width="8"
                        stroke-linecap="round" :stroke-dasharray="RING_C" :stroke-dashoffset="gpuDash" transform="rotate(-90 42 42)" />
              </svg>
              <div class="ring-center">
                <b>{{ Math.round(gpu.usagePct || 0) }}%</b>
                <span>使用率</span>
              </div>
            </div>
          </div>

          <div class="gpu-body">
            <div class="spark-wrap gpu-spark">
              <svg class="spark" :viewBox="'0 0 ' + SPARK_W + ' ' + SPARK_GPU_H" preserveAspectRatio="none" aria-hidden="true">
                <defs>
                  <linearGradient id="hwGpuArea" x1="0" y1="0" x2="0" y2="1">
                    <stop offset="0" stop-color="rgba(168,152,255,.42)" />
                    <stop offset="1" stop-color="rgba(168,152,255,0)" />
                  </linearGradient>
                </defs>
                <path v-if="gpuUsageArea" :d="gpuUsageArea" fill="url(#hwGpuArea)" />
                <path v-if="gpuClockLine" :d="gpuClockLine" fill="none" stroke="#D9A23C" stroke-width="1.5" stroke-linejoin="round" vector-effect="non-scaling-stroke" />
                <path v-if="gpuUsageLine" :d="gpuUsageLine" fill="none" stroke="#8E7CEC" stroke-width="1.8" stroke-linejoin="round" vector-effect="non-scaling-stroke" />
              </svg>
            </div>
            <div class="gpu-tiles">
              <div v-for="t in gpuTiles" :key="t.k" class="gtile">
                <span class="gtile-cap">{{ t.cap }}</span>
                <b :class="t.tone">{{ t.v }}</b>
              </div>
            </div>
          </div>
        </template>
        <div v-else class="card-empty">
          <div class="ce-ico"><Icon name="hardware" :size="24" /></div>
          <div class="ce-title">尚未检测到显卡</div>
          <div class="ce-sub">如果刚开机或驱动仍在加载，稍等片刻会自动刷新。</div>
        </div>
      </GlassCard>
    </div>

    <!-- ======================= bottom: cores | memory / storage / network / power ======================= -->
    <div class="bottom">
      <GlassCard class="p-card panel cores" surface="hybrid" :tint="0.28">
        <div class="p-head">
          <span class="p-title"><Icon name="gauge" :size="16" />每核负载</span>
          <span class="p-note">{{ cores.length }} 线程</span>
        </div>
        <div v-if="cores.length" class="core-grid scroll-y">
          <div v-for="(v, i) in cores" :key="i" class="core" :title="coreTip(i)">
            <span class="core-name">C{{ i }}</span>
            <span class="core-bar">
              <i :class="coreTone(v)" :style="{ width: corePct(v) }"></i>
              <em v-if="corePeaks[i] > 0" :style="{ left: corePct(corePeaks[i]) }"></em>
            </span>
            <span class="core-val">{{ Math.round(v) }}%</span>
          </div>
        </div>
        <div v-else class="card-empty small">
          <div class="ce-title">正在读取每核负载…</div>
        </div>
        <div class="cores-foot">光标停在核心上可查看会话峰值（细线标记）</div>
      </GlassCard>

      <div class="right">
        <div class="rrow top-r">
          <!-- memory -->
          <GlassCard class="p-card panel mini" surface="hybrid" :tint="0.28">
            <div class="p-head">
              <span class="p-title"><Icon name="memory" :size="15" />内存</span>
              <span class="p-note">{{ mem ? fmtBytes(mem.total, 1) : '—' }} 总容量</span>
            </div>
            <template v-if="mem">
              <div class="mem-row">
                <span class="mem-big">{{ fmtBytes(mem.used, 1) }}</span>
                <span class="mem-cap">已用 · {{ fmtPct(mem.ratio, 0) }}</span>
                <span class="mem-avail">可用 {{ fmtBytes(mem.avail, 1) }}</span>
              </div>
              <div class="mem-bar"><i :style="{ width: memBarPct }"></i></div>
              <div class="mem-sub">已提交 {{ fmtBytes(mem.commit, 1) }} / {{ fmtBytes(mem.commitLimit, 1) }} · 缓存 {{ fmtBytes(mem.cache, 1) }}</div>
            </template>
            <div v-else class="mini-empty">等待内存读数…</div>
            <div class="mem-ram" :title="ramTitle"><Icon name="chip" :size="11" />{{ ram.summary || '内存条信息读取中…' }}</div>
          </GlassCard>

          <!-- storage -->
          <GlassCard class="p-card panel mini" surface="hybrid" :tint="0.28">
            <div class="p-head">
              <span class="p-title"><Icon name="disk" :size="15" />存储</span>
              <span class="p-note">活动时间 {{ Math.round(stor.activePct || 0) }}%</span>
            </div>
            <div class="st-model" :title="stor.model">{{ stor.model || '磁盘型号读取中…' }}</div>
            <div class="st-stats">
              <div><span>读取</span><b>{{ fmtSpeed(stor.readBps) }}</b></div>
              <div><span>写入</span><b>{{ fmtSpeed(stor.writeBps) }}</b></div>
            </div>
            <div class="st-drives">
              <div v-for="d in (stor.drives || []).slice(0, 2)" :key="d.name" class="st-drive">
                <span class="st-dname">{{ d.name }}</span>
                <span class="st-dbar"><i :style="{ width: drivePct(d) }"></i></span>
                <span class="st-dtxt">可用 {{ fmtBytes(d.free, 0) }} / {{ fmtBytes(d.total, 0) }}</span>
              </div>
            </div>
          </GlassCard>
        </div>

        <div class="rrow bot-r">
          <!-- network -->
          <GlassCard class="p-card panel mini" surface="hybrid" :tint="0.28">
            <div class="p-head">
              <span class="p-title"><Icon name="wifi" :size="15" />网络</span>
              <span class="p-note nic" :title="net.nic">{{ net.nic || '未检测到活动网卡' }}</span>
            </div>
            <div class="net-row">
              <div class="net-cell"><span>下行</span><b class="down">{{ fmtSpeed(net.downBps) }}</b></div>
              <div class="net-cell"><span>上行</span><b class="up">{{ fmtSpeed(net.upBps) }}</b></div>
            </div>
            <div class="spark-wrap net-spark">
              <svg class="spark" :viewBox="'0 0 ' + SPARK_W + ' ' + SPARK_NET_H" preserveAspectRatio="none" aria-hidden="true">
                <defs>
                  <linearGradient id="hwNetArea" x1="0" y1="0" x2="0" y2="1">
                    <stop offset="0" stop-color="rgba(122,226,206,.4)" />
                    <stop offset="1" stop-color="rgba(122,226,206,0)" />
                  </linearGradient>
                </defs>
                <path v-if="netArea" :d="netArea" fill="url(#hwNetArea)" />
                <path v-if="netLine" :d="netLine" fill="none" stroke="#2CBBA6" stroke-width="1.7" stroke-linejoin="round" vector-effect="non-scaling-stroke" />
              </svg>
            </div>
            <div class="net-foot">近 60 秒下行流量</div>
          </GlassCard>

          <!-- power -->
          <GlassCard class="p-card panel mini" surface="hybrid" :tint="0.28">
            <div class="p-head">
              <span class="p-title"><Icon name="battery" :size="15" />电源</span>
              <span class="p-note">{{ battery.powerStatusText || battery.statusText || '电源状态' }}</span>
            </div>
            <template v-if="battery.hasBattery">
              <div class="pw-row">
                <span class="pw-pct">{{ Math.round(battery.percent || 0) }}<i>%</i></span>
                <span class="pw-txt" :title="batteryText">{{ batteryText }}</span>
              </div>
              <div class="pw-bar" :class="{ low: (battery.percent || 0) <= 20 && !battery.isPluggedIn }"><i :style="{ width: batteryBarPct }"></i></div>
            </template>
            <template v-else>
              <div class="pw-row">
                <span class="pw-none"><Icon name="power" :size="18" /></span>
                <span class="pw-txt">{{ battery.powerStatusText || '电源供电' }} · 未检测到电池</span>
              </div>
            </template>
            <div class="pw-foot"><Icon name="clock" :size="11" />已运行 {{ uptimeText }}（本次开机以来）</div>
          </GlassCard>
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.hw-page { height: 100%; }

/* ---------------- identity bar ---------------- */
.idbar { flex: none; height: 64px; padding: 10px 16px 10px 14px; display: flex; align-items: center; gap: 12px; }
.id-ico { width: 38px; height: 38px; flex: none; border-radius: 13px; display: grid; place-items: center; color: #5A46D0; background: rgba(107, 86, 220, .13); border: 1px solid rgba(107, 86, 220, .32); }
.id-main { flex: 1; min-width: 0; display: flex; flex-direction: column; gap: 3px; }
.id-line1 { display: flex; align-items: baseline; gap: 7px; min-width: 0; font-size: 13px; font-weight: 600; color: #14213A; white-space: nowrap; }
.id-board { overflow: hidden; text-overflow: ellipsis; flex: none; max-width: 46%; }
.id-sep { color: rgba(30, 54, 110, .4); flex: none; }
.id-os { overflow: hidden; text-overflow: ellipsis; flex: 1; min-width: 0; font-weight: 500; color: rgba(28, 44, 80, .78); }
.id-line2 { font-size: 10.5px; color: rgba(30, 48, 84, .66); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; font-variant-numeric: tabular-nums; }

/* ---------------- mid: cpu + gpu ---------------- */
.mid { flex: none; height: 276px; display: grid; grid-template-columns: 1.08fr 1fr; gap: 14px; }
.cpu, .gpu { padding: 15px 18px 14px; display: flex; flex-direction: column; gap: 6px; min-width: 0; overflow: hidden; }
.part-name { flex: none; font-size: 11.5px; font-weight: 500; color: rgba(28, 44, 80, .78); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; line-height: 16px; }
.gpu-ps { margin-left: 6px; font-size: 9.5px; font-weight: 700; color: #5A46D0; padding: 1px 6px; border-radius: 6px; background: rgba(107, 86, 220, .13); border: 1px solid rgba(107, 86, 220, .3); }

.cpu-main, .gpu-main { flex: none; display: flex; align-items: center; gap: 12px; height: 84px; }
.gpu-main { height: 78px; }
.clock-block { flex: 1; min-width: 0; display: flex; flex-direction: column; gap: 2px; }
.clock-line { display: flex; align-items: baseline; gap: 6px; white-space: nowrap; }
.clock-num { font-size: 40px; font-weight: 700; line-height: 1; letter-spacing: -.02em; color: #14213A; font-variant-numeric: tabular-nums; text-shadow: 0 4px 22px rgba(120, 160, 255, .38); }
.clock-num.sm { font-size: 34px; }
.clock-unit { font-size: 14px; font-weight: 600; color: rgba(22, 38, 72, .72); }
.clock-word { font-size: 27px; font-weight: 700; line-height: 1.15; letter-spacing: .01em; color: #14213A; text-shadow: 0 4px 22px rgba(140, 120, 255, .38); }
.clock-cap { font-size: 11px; color: rgba(28, 44, 80, .72); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.clock-sub { font-size: 10px; color: rgba(30, 48, 84, .62); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }

/* Named .gauge on purpose: the glass library ships Tailwind's `.ring` utility (1px box-shadow),
   which would otherwise draw a square outline around the round gauges. */
.gauge { position: relative; width: 84px; height: 84px; flex: none; }
.gauge.sm { width: 76px; height: 76px; }
.gauge svg { display: block; }
.ring-arc { transition: stroke-dashoffset .9s cubic-bezier(.2, .8, .2, 1); filter: drop-shadow(0 0 6px rgba(150, 170, 255, .5)); }
.ring-center { position: absolute; inset: 0; display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 1px; }
.ring-center b { font-size: 19px; font-weight: 700; line-height: 1; color: #14213A; font-variant-numeric: tabular-nums; }
.ring-center span { font-size: 9px; letter-spacing: .08em; color: rgba(28, 44, 80, .66); }

.chips { flex: none; display: flex; align-items: center; gap: 6px; flex-wrap: nowrap; overflow: hidden; height: 24px; }
.chip { flex: none; display: inline-flex; align-items: center; gap: 5px; height: 24px; padding: 0 10px; border-radius: 999px; font-size: 10.5px; color: rgba(28, 44, 80, .74); background: rgba(24, 42, 84, .075); border: 1px solid rgba(24, 42, 84, .095); white-space: nowrap; }
.chip b { font-weight: 600; color: #17253F; font-variant-numeric: tabular-nums; }
.chip.cool b { color: #0A8574; }
.chip.warm b { color: #8A5E06; }
.chip.hot b { color: #C72B47; }
.chip.muted { color: rgba(30, 48, 84, .55); }

.spark-wrap { flex: 1; min-height: 0; display: flex; flex-direction: column; gap: 3px; }
.spark-legend { flex: none; display: flex; align-items: center; gap: 12px; font-size: 9.5px; color: rgba(30, 48, 84, .62); white-space: nowrap; }
.lg-dot { display: inline-block; width: 7px; height: 7px; border-radius: 50%; margin-right: 4px; vertical-align: -0.5px; }
.lg-dot.use { background: #4C82F0; }
.lg-dot.clk { background: #D9A23C; }
.spark { flex: 1; min-height: 0; width: 100%; height: 100%; display: block; overflow: visible; }

.gpu-tabs { display: flex; align-items: center; gap: 3px; padding: 2px; border-radius: 10px; background: rgba(24, 42, 84, .063); border: 1px solid rgba(24, 42, 84, .072); }
.gpu-tab { height: 20px; min-height: 20px; padding: 0 8px; gap: 0; border: 0; border-radius: 7px; flex: none; color: rgba(28, 44, 80, .74); font-size: 10px; font-weight: 600; line-height: 1; white-space: nowrap; transition: color .16s ease; }
.gpu-tab:hover { color: #0E1A30; }
.gpu-tab.on { color: #171238; }
.gpu-tab.on:hover { color: #171238; }
.gpu-tab.on::after {
  content: ''; position: absolute; inset: 0; z-index: -1; border-radius: 7px; pointer-events: none;
  background: linear-gradient(135deg, rgba(207, 196, 255, .94), rgba(168, 152, 255, .94));
  box-shadow: inset 0 1px 0 rgba(255, 255, 255, .4), 0 0 10px rgba(107, 86, 220, .22);
}

.gpu-body { flex: 1; min-height: 0; display: flex; gap: 12px; align-items: stretch; }
.gpu-spark { flex: 1; min-width: 0; justify-content: flex-end; }
.gpu-tiles { flex: none; width: 184px; display: grid; grid-template-columns: 1fr 1fr; grid-template-rows: 1fr 1fr; gap: 5px; }
.gtile { display: flex; flex-direction: column; justify-content: center; gap: 1px; padding: 0 8px; border-radius: 10px; background: rgba(24, 42, 84, .063); border: 1px solid rgba(24, 42, 84, .072); min-width: 0; overflow: hidden; }
.gtile-cap { font-size: 9px; color: rgba(30, 48, 84, .66); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.gtile b { font-size: 13px; font-weight: 600; color: #17253F; font-variant-numeric: tabular-nums; white-space: nowrap; line-height: 1.2; }
.gtile b.cool { color: #0A8574; }
.gtile b.warm { color: #8A5E06; }
.gtile b.hot { color: #C72B47; }

/* ---------------- bottom ---------------- */
.bottom { flex: 1; min-height: 0; display: flex; gap: 14px; }
.cores { flex: none; width: 238px; padding: 14px 14px 10px 16px; display: flex; flex-direction: column; min-height: 0; }
.core-grid { flex: 1; min-height: 0; margin-top: 9px; padding-right: 4px; display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); grid-auto-rows: 21px; gap: 1px 10px; align-content: start; }
.core { display: flex; align-items: center; gap: 5px; min-width: 0; }
.core-name { width: 20px; flex: none; font-size: 9px; font-weight: 600; color: rgba(28, 44, 80, .68); letter-spacing: .01em; }
.core-bar { position: relative; flex: 1; min-width: 20px; height: 5px; border-radius: 3px; background: rgba(30, 54, 110, .13); }
.core-bar i { display: block; height: 100%; border-radius: 3px; background: linear-gradient(90deg, #4C82F0, #1FAE98); }
.core-bar i.warm { background: linear-gradient(90deg, #D9A23C, #E89A4A); }
.core-bar i.hot { background: linear-gradient(90deg, #F07A62, #E85878); }
.core-bar em { position: absolute; top: -2px; bottom: -2px; width: 1.5px; margin-left: -1px; border-radius: 1px; background: rgba(20, 33, 58, .55); }
.core-val { width: 26px; flex: none; text-align: right; font-size: 9px; color: #2A3C5E; font-variant-numeric: tabular-nums; }
.cores-foot { flex: none; margin-top: 6px; padding-top: 7px; border-top: 1px solid rgba(24, 42, 84, .063); font-size: 9.5px; color: rgba(30, 48, 84, .58); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }

.right { flex: 1; min-width: 0; display: flex; flex-direction: column; gap: 14px; }
.rrow { display: flex; gap: 14px; min-height: 0; }
.top-r { flex: none; height: 152px; }
.bot-r { flex: 1; }
.mini { flex: 1; min-width: 0; padding: 13px 15px 11px; display: flex; flex-direction: column; gap: 5px; overflow: hidden; }
.panel.mini .p-note { overflow: hidden; text-overflow: ellipsis; max-width: 190px; }

.mem-row { flex: none; display: flex; align-items: baseline; gap: 7px; white-space: nowrap; margin-top: 1px; }
.mem-big { font-size: 25px; font-weight: 700; line-height: 1.1; color: #14213A; font-variant-numeric: tabular-nums; letter-spacing: -.01em; }
.mem-cap { font-size: 10.5px; color: rgba(28, 44, 80, .72); }
.mem-avail { margin-left: auto; font-size: 10.5px; color: #0A8574; font-variant-numeric: tabular-nums; }
.mem-bar { flex: none; height: 6px; border-radius: 3px; background: rgba(30, 54, 110, .13); overflow: hidden; }
.mem-bar i { display: block; height: 100%; border-radius: 3px; background: linear-gradient(90deg, #4C82F0, #7EA2F2, #1FAE98); box-shadow: 0 0 8px rgba(140, 180, 255, .45); transition: width .8s cubic-bezier(.2, .8, .2, 1); }
.mem-sub { flex: none; font-size: 10px; color: rgba(30, 48, 84, .68); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; font-variant-numeric: tabular-nums; }
.mem-ram { flex: none; display: flex; align-items: center; gap: 5px; font-size: 10px; color: rgba(28, 44, 80, .74); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.mem-ram .ico { color: rgba(44, 99, 214, .85); }
.mini-empty { font-size: 11px; color: rgba(30, 48, 84, .64); }

.st-model { flex: none; font-size: 11.5px; font-weight: 500; color: rgba(20, 33, 58, .88); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; margin-top: 1px; }
.st-stats { flex: none; display: flex; gap: 8px; }
.st-stats div { flex: 1; display: flex; align-items: baseline; gap: 6px; padding: 4px 8px; border-radius: 9px; background: rgba(24, 42, 84, .063); border: 1px solid rgba(24, 42, 84, .063); min-width: 0; white-space: nowrap; }
.st-stats span { font-size: 9.5px; color: rgba(30, 48, 84, .66); flex: none; }
.st-stats b { font-size: 11.5px; font-weight: 600; color: #17253F; font-variant-numeric: tabular-nums; overflow: hidden; text-overflow: ellipsis; }
.st-drives { flex: none; display: flex; flex-direction: column; gap: 3px; }
.st-drive { display: flex; align-items: center; gap: 6px; height: 15px; font-size: 9.5px; white-space: nowrap; }
.st-dname { width: 20px; flex: none; font-weight: 700; color: #2A3C5E; }
.st-dbar { flex: 1; min-width: 20px; height: 4px; border-radius: 2px; background: rgba(30, 54, 110, .13); overflow: hidden; }
.st-dbar i { display: block; height: 100%; border-radius: 2px; background: linear-gradient(90deg, #4C82F0, #1FAE98); }
.st-dtxt { flex: none; color: rgba(30, 48, 84, .66); font-variant-numeric: tabular-nums; }

.net-row { flex: none; display: flex; gap: 10px; margin-top: 2px; }
.net-cell { flex: 1; min-width: 0; display: flex; flex-direction: column; gap: 1px; padding: 5px 10px; border-radius: 11px; background: rgba(24, 42, 84, .063); border: 1px solid rgba(24, 42, 84, .072); }
.net-cell span { font-size: 9.5px; color: rgba(30, 48, 84, .66); letter-spacing: .04em; }
.net-cell b { font-size: 15px; font-weight: 600; font-variant-numeric: tabular-nums; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; line-height: 1.25; }
.net-cell b.down { color: #0A8574; }
.net-cell b.up { color: #2B4FAE; }
.net-spark { margin-top: 2px; }
.net-foot { flex: none; font-size: 9px; color: rgba(30, 48, 84, .54); white-space: nowrap; }

.pw-row { flex: none; display: flex; align-items: center; gap: 10px; margin-top: 4px; min-width: 0; }
.pw-pct { flex: none; font-size: 30px; font-weight: 700; line-height: 1; color: #14213A; font-variant-numeric: tabular-nums; letter-spacing: -.01em; }
.pw-pct i { font-size: 14px; font-weight: 600; font-style: normal; color: rgba(22, 38, 72, .70); margin-left: 2px; }
.pw-txt { flex: 1; min-width: 0; font-size: 11px; color: rgba(22, 38, 72, .82); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.pw-none { flex: none; width: 34px; height: 34px; border-radius: 12px; display: grid; place-items: center; color: #2B4FAE; background: rgba(76, 116, 226, .11); border: 1px solid rgba(76, 116, 226, .26); }
.pw-bar { flex: none; height: 6px; border-radius: 3px; background: rgba(30, 54, 110, .13); overflow: hidden; }
.pw-bar i { display: block; height: 100%; border-radius: 3px; background: linear-gradient(90deg, #1FAE98, #52D6C1); }
.pw-bar.low i { background: linear-gradient(90deg, #F07A62, #E85878); }
.pw-foot { flex: none; margin-top: auto; display: flex; align-items: center; gap: 5px; font-size: 10px; color: rgba(30, 48, 84, .66); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.pw-foot .ico { color: rgba(44, 99, 214, .8); }

.card-empty { flex: 1; min-height: 0; display: flex; flex-direction: column; align-items: center; justify-content: center; text-align: center; gap: 5px; }
.card-empty.small { gap: 0; }
.ce-ico { width: 46px; height: 46px; border-radius: 15px; display: grid; place-items: center; color: rgba(200, 190, 255, .9); background: rgba(107, 86, 220, .1); border: 1px solid rgba(107, 86, 220, .22); }
.ce-title { font-size: 12.5px; font-weight: 600; color: rgba(226, 236, 255, .92); }
.ce-sub { font-size: 10.5px; color: rgba(30, 48, 84, .64); }
</style>
