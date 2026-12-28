<script setup>
import { computed, onActivated, onBeforeUnmount, onDeactivated, ref, watch } from 'vue'
import { GlassCard, GlassButton, GlassSwitch } from '@thegw/liquidglass-vue'
import Icon from '../components/Icon.vue'
import {
  state, refreshHwFull, setAutoStart, scheduleShutdown, cancelShutdown, openDriver,
  refreshShutdown, pushToast
} from '../store'
import { fmtBytes, fmtUptime, fmtHms, fmtClock } from '../format'

// ---------------------------------------------------------------- shared data
const hw = computed(() => state.hwFull || {})
const gpus = computed(() => (Array.isArray(hw.value.gpus) ? hw.value.gpus : []))
const gpu0 = computed(() => gpus.value[0] || null)
const fans = computed(() => (Array.isArray(hw.value.fans) ? hw.value.fans : []))
const battery = computed(() => hw.value.battery || { hasBattery: false })

const clamp01 = (v) => Math.min(1, Math.max(0, Number(v) || 0))

// ---------------------------------------------------------------- fan card (static icon on purpose)
function shortName(name) {
  const s = String(name || '显卡')
  return s.length > 22 ? s.slice(0, 22) + '…' : s
}

// System fans come first; a GPU fan is appended when the driver reports one so laptops with a
// single EC fan still show both. The icon never rotates: a permanent CSS animation would keep
// the glass surfaces re-sampling while the page sits idle.
const fanRows = computed(() => {
  const rows = []
  for (const f of fans.value) {
    const has = !!(f.hasRpm && f.rpm > 0)
    rows.push({
      key: 'sys-' + rows.length, name: f.name || '系统风扇', rpm: has ? Math.round(f.rpm) + ' RPM' : (f.dutyPct > 0 ? Math.round(f.dutyPct) + '%' : '—'),
      has, duty: Math.round(f.dutyPct || 0), temp: f.tempC != null ? f.tempC : null, kind: f.activeCooling ? '主动散热' : (f.source || '')
    })
  }
  for (const g of gpus.value) {
    if (g.hasFanRpm && g.fanRpm > 0) {
      rows.push({ key: 'gpu-' + rows.length, name: shortName(g.name) + ' 风扇', rpm: Math.round(g.fanRpm) + ' RPM', has: true, duty: g.hasFan ? Math.round(g.fanPct || 0) : 0, temp: g.hasTemp ? g.tempC : null, kind: '显卡风扇' })
    } else if (g.hasFan) {
      // Keep a real 0% reading: many NVIDIA cards stop their fans at idle and still report it.
      rows.push({ key: 'gpu-' + rows.length, name: shortName(g.name) + ' 风扇', rpm: Math.round(g.fanPct || 0) + '%', has: true, duty: Math.round(g.fanPct || 0), temp: g.hasTemp ? g.tempC : null, kind: '显卡风扇' })
    }
  }
  return rows
})
const primaryFan = computed(() => fanRows.value.find((r) => r.has) || fanRows.value[0] || null)
const fanSplit = computed(() => {
  const f = primaryFan.value
  if (!f || !f.has) return { num: '—', unit: '' }
  const raw = String(f.rpm)
  const sp = raw.indexOf(' ')
  return sp > 0 ? { num: raw.slice(0, sp), unit: raw.slice(sp + 1) } : { num: raw, unit: '' }
})
// When no fan interface exists, still show CPU/GPU temperatures so the card is not completely empty.
const fanTemps = computed(() => {
  const parts = []
  const c = hw.value.cpu || {}
  if (c.hasTemp && c.tempC > 0) parts.push('CPU ' + Math.round(c.tempC) + '°C')
  const g = gpu0.value
  if (g && g.hasTemp && g.tempC > 0) parts.push('显卡 ' + Math.round(g.tempC) + '°C')
  return parts
})

// ---------------------------------------------------------------- battery card
const batPct = computed(() => {
  const b = battery.value
  if (!b.hasBattery) return 0
  return Math.round(clamp01(b.chargeRatio || (b.percent || 0) / 100) * 100)
})
// Ring geometry uses a 3 % dead band so the stroke transition only runs on a real change.
const BR = 42
const BC = 2 * Math.PI * BR
const batShown = ref(0)
watch(batPct, (p) => {
  const r = p / 100
  if (Math.abs(r - batShown.value) >= 0.03) batShown.value = r
}, { immediate: true })
const batDash = computed(() => BC * (1 - batShown.value))
const batTone = computed(() => {
  const b = battery.value
  if (b.isCharging) return '#0F9C86'
  if ((b.percent || 0) <= 20 && !b.isPluggedIn) return '#E0455C'
  return '#0F9C86'
})

function wh(mwh) {
  const v = Number(mwh) || 0
  return v > 0 ? (v / 1000).toFixed(1) + ' Wh' : '—'
}
const batStatus = computed(() => {
  const b = battery.value
  if (!b.hasBattery) return ''
  if (b.statusText) return b.statusText
  if (b.isCharging) return '正在充电'
  if (b.isPluggedIn) return '已接通电源'
  if (b.isDischarging) return '正在放电'
  return '电池供电'
})
const batPower = computed(() => {
  const b = battery.value
  if (!b.hasBattery) return ''
  if (b.hasChargeRate && b.chargeW > 0.05) return '充电功率 ' + (Math.round(b.chargeW * 10) / 10) + ' W'
  if (b.hasDischargeRate && b.dischargeW > 0.05) return '放电功率 ' + (Math.round(b.dischargeW * 10) / 10) + ' W'
  return b.powerStatusText || '未读取到充放电功率'
})
const batEstimate = computed(() => {
  const b = battery.value
  if (!b.hasBattery) return ''
  if (b.isCharging && b.timeToFull != null) return '预计 ' + fmtUptime(b.timeToFull) + '后充满'
  if (!b.isPluggedIn && b.timeRemaining != null) return '预计还可使用 ' + fmtUptime(b.timeRemaining)
  if (b.isPluggedIn) return '接通电源时不计算剩余时间'
  return '系统暂未给出预计时间'
})
const batTiles = computed(() => {
  const b = battery.value
  if (!b.hasBattery) return []
  return [
    { k: '健康度', v: b.hasHealth && b.healthPct > 0 ? Math.round(b.healthPct) + '%' : '—', tone: b.hasHealth && b.healthPct > 0 && b.healthPct < 80 ? 'warm' : '' },
    { k: '循环次数', v: b.cycleCount > 0 ? b.cycleCount + ' 次' : '—', tone: '' },
    { k: '当前电压', v: b.voltage > 0 ? (Math.round(b.voltage * 100) / 100).toFixed(2) + ' V' : '—', tone: '' },
    { k: '设计容量', v: wh(b.designMwh), tone: '' },
    { k: '满充容量', v: wh(b.fullMwh), tone: '' },
    { k: '电池类型', v: b.chemistry || '—', tone: '' }
  ]
})
const batCapPct = computed(() => {
  const b = battery.value
  if (!b.hasBattery || !(b.fullMwh > 0) || !(b.currentMwh > 0)) return 0
  return Math.round(clamp01(b.currentMwh / b.fullMwh) * 100)
})

// ---------------------------------------------------------------- auto start card
const autoBusy = ref(false)
async function onAutoToggle(next) {
  if (autoBusy.value) return
  const want = !!next
  if (want === state.autoStart) return
  autoBusy.value = true
  try { await setAutoStart(want) } finally { autoBusy.value = false }
}

// ---------------------------------------------------------------- driver card
const driverBusy = ref(false)
const driverInfo = computed(() => {
  const g = gpu0.value
  if (!g) return { supported: false, vendorName: '', url: '' }
  const d = g.driver || {}
  return { supported: !!d.supported, vendorName: d.vendorName || '', url: d.url || '' }
})
async function onOpenDriver() {
  if (driverBusy.value || !driverInfo.value.supported) return
  driverBusy.value = true
  try { await openDriver(0) } finally { driverBusy.value = false }
}

// ---------------------------------------------------------------- shutdown card
const presetLabel = (m) => (m < 60 ? m + ' 分钟' : (m % 60 === 0 ? m / 60 + ' 小时' : Math.floor(m / 60) + ' 小时 ' + (m % 60) + ' 分'))

const custom = ref(30)
const sdBusy = ref(false)
const remain = ref(0)
const sdActive = computed(() => !!(state.shutdown.active && state.shutdown.deadlineUtc))
let sdTimer = 0

function clampMinutes(v) {
  const min = Number(state.shutdownMin) || 1
  const max = Number(state.shutdownMax) || 1440
  const n = Math.round(Number(v) || 0)
  return Math.min(max, Math.max(min, n))
}

// The countdown text only changes when the displayed second changes, and the timer only runs
// while a shutdown is actually scheduled; no permanent CSS animation is involved.
function tickShutdown() {
  const d = state.shutdown
  if (!d.active || !d.deadlineUtc) {
    if (remain.value !== 0) remain.value = 0
    return
  }
  const ms = Math.max(0, d.deadlineUtc - Date.now())
  const s = Math.ceil(ms / 1000)
  if (s !== remain.value) remain.value = s
  if (ms <= 0) {
    stopTimer()
    // The deadline passed: ask the host whether Windows really has a shutdown pending
    // (it may have been cancelled outside this app).
    refreshShutdown().then(() => { syncTimer() })
  }
}
function stopTimer() {
  if (sdTimer) { clearInterval(sdTimer); sdTimer = 0 }
}
function syncTimer() {
  if (sdActive.value) {
    if (!sdTimer) sdTimer = setInterval(tickShutdown, 400)
  } else {
    stopTimer()
  }
  tickShutdown()
}
watch(() => [state.shutdown.active, state.shutdown.deadlineUtc], syncTimer)

const sdDeadlineText = computed(() => {
  const d = state.shutdown
  if (!d.active || !d.deadlineUtc) return ''
  const t = new Date(d.deadlineUtc)
  const now = new Date()
  const day0 = new Date(now.getFullYear(), now.getMonth(), now.getDate()).getTime()
  const dayT = new Date(t.getFullYear(), t.getMonth(), t.getDate()).getTime()
  const diffDays = Math.round((dayT - day0) / 86400000)
  const prefix = diffDays === 0 ? '今天 ' : diffDays === 1 ? '明天 ' : (t.getMonth() + 1) + ' 月 ' + t.getDate() + ' 日 '
  return prefix + fmtClock(d.deadlineUtc) + ' 关机'
})

function setCustom(v) {
  const n = Number(v)
  if (!isFinite(n)) return
  const next = clampMinutes(n)
  if (next !== custom.value) custom.value = next
}
function stepCustom(delta) {
  setCustom(clampMinutes(custom.value + delta))
}
function onCustomInput(e) {
  const raw = String(e.target.value || '').replace(/[^0-9]/g, '')
  const n = raw ? parseInt(raw, 10) : NaN
  // While typing, keep whatever digits are there (clamped only when it is a number);
  // the range check happens when the countdown is started.
  if (!isFinite(n)) return
  const max = Number(state.shutdownMax) || 1440
  const v = Math.min(max, n)
  if (v !== n) e.target.value = String(v)
  custom.value = v
}
function pickPreset(m) {
  custom.value = clampMinutes(m)
}

function startCountdown() {
  if (sdBusy.value) return
  const raw = Math.round(Number(custom.value))
  const min = Number(state.shutdownMin) || 1
  const max = Number(state.shutdownMax) || 1440
  if (!isFinite(raw) || raw < min || raw > max) {
    pushToast('请输入 ' + min + '–' + max + ' 之间的整数分钟。', true)
    return
  }
  sdBusy.value = true
  scheduleShutdown(raw).finally(() => { sdBusy.value = false; syncTimer() })
}
function stopCountdown() {
  if (sdBusy.value || !sdActive.value) return
  sdBusy.value = true
  cancelShutdown().finally(() => { sdBusy.value = false; syncTimer() })
}

onActivated(() => {
  refreshHwFull()
  syncTimer()
})
onDeactivated(stopTimer)
onBeforeUnmount(stopTimer)
</script>

<template>
  <div class="page tools-page">
    <!-- ======================= top row: fan | battery | auto start + driver ======================= -->
    <div class="top">
      <!-- fan -->
      <GlassCard class="p-card fan" surface="hybrid" :tint="0.3">
        <div class="p-head">
          <span class="p-title"><Icon name="fan" :size="16" />散热风扇</span>
          <span class="p-note">实时转速</span>
        </div>

        <template v-if="primaryFan">
          <div class="fan-hero">
            <div class="fan-badge"><Icon name="fan" :size="34" :stroke="1.5" /></div>
            <div class="fan-main">
              <div class="fan-rpm">
                <span class="fan-num">{{ fanSplit.num }}</span>
                <span class="fan-unit">{{ fanSplit.unit || (primaryFan.has ? '' : '无转速读数') }}</span>
              </div>
              <div class="fan-name" :title="primaryFan.name">{{ primaryFan.name }}</div>
            </div>
          </div>

          <div class="fan-metrics">
            <div class="fmetric">
              <span>占空比</span>
              <b>{{ primaryFan.duty > 0 ? primaryFan.duty + '%' : '—' }}</b>
              <i class="fbar"><em :style="{ width: Math.min(100, primaryFan.duty || 0) + '%' }"></em></i>
            </div>
            <div class="fmetric">
              <span>温度</span>
              <b :class="primaryFan.temp >= 80 ? 'hot' : (primaryFan.temp >= 65 ? 'warm' : '')">{{ primaryFan.temp != null && primaryFan.temp > 0 ? Math.round(primaryFan.temp) + '°C' : '—' }}</b>
              <i class="fbar temp"><em :style="{ width: Math.min(100, Math.max(0, Number(primaryFan.temp) || 0)) + '%' }"></em></i>
            </div>
          </div>

          <div class="fan-list scroll-y">
            <div v-for="f in fanRows" :key="f.key" class="fan-row" :class="{ on: f.key === primaryFan.key }">
              <span class="fr-dot"></span>
              <span class="fr-name" :title="f.name">{{ f.name }}</span>
              <span class="fr-kind">{{ f.kind }}</span>
              <span class="fr-val">{{ f.rpm }}</span>
            </div>
          </div>
          <div class="fan-foot">图标为静态显示；转速、占空比与温度跟随硬件读数实时刷新。</div>
        </template>
        <div v-else class="empty">
          <div class="empty-ico"><Icon name="fan" :size="26" :stroke="1.5" /></div>
          <div class="empty-title">此设备未提供风扇转速</div>
          <div class="empty-sub">已尝试 Clevo DCHU、Win32_Fan 与 NVIDIA 显卡风扇接口。多数台式机、AMD 显卡或其他品牌笔记本的风扇只由厂商驱动 / 内核驱动暴露，普通权限读不到。</div>
          <div v-if="fanTemps.length" class="empty-temp">当前温度：{{ fanTemps.join(' · ') }}</div>
        </div>
      </GlassCard>

      <!-- battery -->
      <GlassCard class="p-card battery" surface="hybrid" :tint="0.3">
        <div class="p-head">
          <span class="p-title"><Icon name="battery" :size="16" />电池</span>
          <span class="p-note bat-dev" :title="battery.deviceName">{{ battery.hasBattery ? (battery.deviceName || '笔记本电池') : '未检测到电池' }}</span>
        </div>

        <template v-if="battery.hasBattery">
          <div class="bat-top">
            <div class="bat-ring">
              <svg viewBox="0 0 104 104" width="104" height="104" aria-hidden="true">
                <defs>
                  <linearGradient id="tlBatRing" x1="0" y1="0" x2="1" y2="1">
                    <stop offset="0" stop-color="#6E95EE" />
                    <stop offset=".55" stop-color="#2CBBA6" />
                    <stop offset="1" stop-color="#22B09B" />
                  </linearGradient>
                </defs>
                <circle cx="52" cy="52" :r="BR" fill="none" stroke="rgba(30,54,110,.15)" stroke-width="9" />
                <circle class="ring-arc" cx="52" cy="52" :r="BR" fill="none" stroke="url(#tlBatRing)" stroke-width="9" stroke-linecap="round"
                        :stroke-dasharray="BC" :stroke-dashoffset="batDash" transform="rotate(-90 52 52)" />
              </svg>
              <div class="bat-center">
                <b>{{ Math.round(battery.percent || 0) }}<i>%</i></b>
                <span>剩余电量</span>
              </div>
            </div>
            <div class="bat-info">
              <div class="bat-status"><span class="bat-dot" :style="{ background: batTone, boxShadow: '0 0 8px ' + batTone }"></span>{{ batStatus }}</div>
              <div class="bat-line"><Icon name="bolt" :size="12" /><span>{{ batPower }}</span></div>
              <div class="bat-line"><Icon name="clock" :size="12" /><span>{{ batEstimate }}</span></div>
            </div>
          </div>

          <div class="bat-grid">
            <div v-for="t in batTiles" :key="t.k" class="btile">
              <span>{{ t.k }}</span>
              <b :class="t.tone">{{ t.v }}</b>
            </div>
          </div>

          <div class="bat-cap">
            <div class="bat-cap-line">
              <span>当前容量</span>
              <b>{{ wh(battery.currentMwh) }}<template v-if="battery.fullMwh > 0"> / {{ wh(battery.fullMwh) }} 满充</template></b>
            </div>
            <div class="bat-cap-bar"><i :style="{ width: batCapPct + '%' }"></i></div>
          </div>
          <div class="bat-foot">长时间插电使用可开启 Windows 的电池养护模式，延缓容量衰减。</div>
        </template>
        <div v-else class="empty">
          <div class="empty-ico"><Icon name="power" :size="26" :stroke="1.5" /></div>
          <div class="empty-title">未检测到电池</div>
          <div class="empty-sub">台式机或由外部电源供电的设备没有电池信息；当前状态：{{ battery.powerStatusText || '电源供电' }}。</div>
        </div>
      </GlassCard>

      <!-- auto start + driver -->
      <div class="side">
        <GlassCard class="p-card autostart" surface="hybrid" :tint="0.3">
          <div class="p-head">
            <span class="p-title"><Icon name="startup" :size="16" />开机自启动</span>
            <span class="state-pill" :class="{ on: state.autoStart }">{{ state.autoStart ? '已开启' : '已关闭' }}</span>
          </div>
          <div class="as-row">
            <GlassSwitch :model-value="state.autoStart" theme="light" size="md" label="" :disabled="autoBusy" @update:model-value="onAutoToggle" />
            <div class="as-txt">
              <div class="as-title">{{ state.autoStart ? '登录 Windows 后自动启动' : '登录 Windows 后不会自动启动' }}</div>
              <div class="as-sub">只写入当前用户的启动项，不需要管理员权限，可随时关闭。</div>
            </div>
          </div>
          <div class="as-path" :title="state.startupPath"><Icon name="folder" :size="11" />{{ state.startupPath || '未获取到程序路径' }}</div>
        </GlassCard>

        <GlassCard class="p-card driver" surface="hybrid" :tint="0.3">
          <div class="p-head">
            <span class="p-title"><Icon name="download" :size="16" />显卡驱动</span>
            <span v-if="driverInfo.vendorName" class="vendor" :class="{ off: !driverInfo.supported }">{{ driverInfo.vendorName }}</span>
          </div>
          <template v-if="gpu0">
            <div class="dv-gpu" :title="gpu0.name">{{ gpu0.name }}</div>
            <div class="dv-ver">当前驱动版本 <b>{{ gpu0.driverVersion || '未知' }}</b></div>
            <GlassButton class="dv-btn" size="md" surface="liquid" icon-position="end" :disabled="driverBusy || !driverInfo.supported" @click="onOpenDriver">
              {{ driverInfo.supported ? '前往 ' + driverInfo.vendorName + ' 官网' : '未识别显卡厂商' }}
              <template #icon><Icon name="arrow" :size="14" :stroke="2" /></template>
            </GlassButton>
            <div class="dv-note">{{ driverInfo.supported ? '在默认浏览器中打开官方驱动下载页面' : '未识别到可匹配的显卡厂商，不会打开网页' }}</div>
          </template>
          <div v-else class="empty small">
            <div class="empty-title">未检测到显卡</div>
            <div class="empty-sub">稍等片刻会自动刷新。</div>
          </div>
        </GlassCard>
      </div>
    </div>

    <!-- ======================= shutdown card ======================= -->
    <GlassCard class="p-card shutdown" surface="hybrid" :tint="0.3">
      <div class="p-head">
        <span class="p-title"><Icon name="clock" :size="16" />定时关机</span>
        <span class="state-pill" :class="{ on: sdActive }">{{ sdActive ? '已安排' : '未设置' }}</span>
      </div>

      <div class="sd-body">
        <div class="sd-state">
          <div class="sd-cap">距离关机还有</div>
          <div class="sd-count" :class="{ on: sdActive }">{{ sdActive ? fmtHms(remain) : '--:--:--' }}</div>
          <div class="sd-when">{{ sdActive ? sdDeadlineText : '选择右侧的时长后开始倒计时' }}</div>
        </div>

        <div class="sd-pick">
          <div class="sd-cap">选择倒计时时长</div>
          <div class="sd-presets">
            <GlassButton v-for="m in state.shutdownPresets" :key="m" class="preset" :class="{ on: custom === m }" size="sm" surface="frosted" :tint="0.1" :disabled="sdBusy" @click="pickPreset(m)">{{ presetLabel(m) }}</GlassButton>
          </div>
          <div class="sd-stepper">
            <GlassButton class="step" size="sm" surface="frosted" :tint="0.08" :disabled="sdBusy || custom <= state.shutdownMin" title="减少 5 分钟" @click="stepCustom(-5)">-5</GlassButton>
            <GlassButton class="step" size="sm" surface="frosted" :tint="0.08" :disabled="sdBusy || custom <= state.shutdownMin" title="减少 1 分钟" @click="stepCustom(-1)">-1</GlassButton>
            <label class="sd-input">
              <input type="text" inputmode="numeric" :value="custom" :aria-label="'关机倒计时分钟数'" :disabled="sdBusy" @input="onCustomInput" @blur="setCustom(custom)" />
              <span>分钟</span>
            </label>
            <GlassButton class="step" size="sm" surface="frosted" :tint="0.08" :disabled="sdBusy || custom >= state.shutdownMax" title="增加 1 分钟" @click="stepCustom(1)">+1</GlassButton>
            <GlassButton class="step" size="sm" surface="frosted" :tint="0.08" :disabled="sdBusy || custom >= state.shutdownMax" title="增加 5 分钟" @click="stepCustom(5)">+5</GlassButton>
            <span class="sd-range">{{ state.shutdownMin }}–{{ state.shutdownMax }} 分钟</span>
          </div>
        </div>

        <div class="sd-act">
          <GlassButton class="sd-start" size="md" surface="liquid" icon-position="start" :disabled="sdBusy" @click="startCountdown">
            <template #icon><Icon name="power" :size="15" :stroke="2" /></template>
            {{ sdActive ? '更新倒计时' : '开始倒计时' }}
          </GlassButton>
          <GlassButton class="sd-cancel" size="sm" surface="frosted" :tint="0.12" :disabled="sdBusy || !sdActive" @click="stopCountdown">取消定时关机</GlassButton>
        </div>
      </div>

      <div class="sd-foot"><Icon name="sparkle" :size="12" />可设置 1–1440 分钟；计划交给 Windows 后，关闭本窗口也会按时关机。到时间前请保存好正在编辑的文件。</div>
    </GlassCard>
  </div>
</template>

<style scoped>
.tools-page { height: 100%; }

/* ---------------- top row ---------------- */
.top { flex: none; height: 396px; display: flex; gap: 14px; }
.fan { flex: none; width: 286px; padding: 15px 16px 12px 17px; display: flex; flex-direction: column; gap: 8px; min-width: 0; overflow: hidden; }
.battery { flex: 1; min-width: 0; padding: 15px 18px 12px; display: flex; flex-direction: column; gap: 8px; overflow: hidden; }
.side { flex: none; width: 274px; display: flex; flex-direction: column; gap: 14px; min-width: 0; }
.autostart, .driver { flex: 1; min-height: 0; padding: 13px 15px 11px; display: flex; flex-direction: column; gap: 6px; overflow: hidden; }

.state-pill { flex: none; font-size: 10px; font-weight: 700; line-height: 1; padding: 4px 8px; border-radius: 999px; color: rgba(28, 44, 80, .74); background: rgba(24, 42, 84, .072); border: 1px solid rgba(24, 42, 84, .11); white-space: nowrap; }
.state-pill.on { color: #0A8574; background: rgba(31, 174, 152, .13); border-color: rgba(31, 174, 152, .4); }

/* ---------------- fan ---------------- */
.fan-hero { flex: none; display: flex; align-items: center; gap: 13px; margin-top: 4px; }
.fan-badge {
  width: 66px; height: 66px; flex: none; border-radius: 22px; display: grid; place-items: center; color: #2B4FAE;
  background: radial-gradient(circle at 34% 28%, rgba(255, 255, 255, .92), rgba(126, 170, 255, .24) 58%, rgba(126, 170, 255, .1));
  border: 1px solid rgba(110, 149, 238, .4); box-shadow: 0 0 22px rgba(76, 130, 240, .18), inset 0 1px 0 rgba(255, 255, 255, .7);
}
.fan-main { flex: 1; min-width: 0; display: flex; flex-direction: column; gap: 3px; }
.fan-rpm { display: flex; align-items: baseline; gap: 5px; white-space: nowrap; }
.fan-num { font-size: 36px; font-weight: 700; line-height: 1; letter-spacing: -.02em; color: #14213A; font-variant-numeric: tabular-nums; text-shadow: 0 4px 22px rgba(110, 150, 255, .38); }
.fan-unit { font-size: 12.5px; font-weight: 600; color: rgba(22, 38, 72, .72); }
.fan-name { font-size: 10.5px; color: rgba(28, 44, 80, .68); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }

.fan-metrics { flex: none; display: grid; grid-template-columns: 1fr 1fr; gap: 8px; }
.fmetric { display: flex; flex-direction: column; gap: 3px; padding: 8px 10px 9px; border-radius: 13px; background: rgba(24, 42, 84, .063); border: 1px solid rgba(24, 42, 84, .072); min-width: 0; }
.fmetric span { font-size: 9.5px; color: rgba(30, 48, 84, .66); letter-spacing: .04em; }
.fmetric b { font-size: 16px; font-weight: 600; color: #17253F; font-variant-numeric: tabular-nums; white-space: nowrap; line-height: 1.2; }
.fmetric b.warm { color: #8A5E06; }
.fmetric b.hot { color: #C72B47; }
.fbar { display: block; height: 4px; border-radius: 2px; background: rgba(30, 54, 110, .13); overflow: hidden; margin-top: 2px; }
.fbar em { display: block; height: 100%; border-radius: 2px; background: linear-gradient(90deg, #4C82F0, #1FAE98); }
.fbar.temp em { background: linear-gradient(90deg, #1FAE98, #D9A23C 62%, #E85878); }

.fan-list { flex: 1; min-height: 0; display: flex; flex-direction: column; gap: 2px; padding-right: 3px; }
.fan-row { flex: none; display: flex; align-items: center; gap: 6px; height: 28px; padding: 0 8px; border-radius: 9px; background: rgba(24, 42, 84, .045); font-size: 10.5px; white-space: nowrap; }
.fan-row.on { background: rgba(31, 174, 152, .1); }
.fr-dot { width: 5px; height: 5px; flex: none; border-radius: 50%; background: rgba(30, 54, 110, .4); }
.fan-row.on .fr-dot { background: #1FAE98; box-shadow: 0 0 6px rgba(31, 174, 152, .6); }
.fr-name { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; font-weight: 600; color: rgba(20, 33, 58, .86); }
.fr-kind { flex: none; font-size: 9px; color: rgba(30, 48, 84, .55); }
.fr-val { flex: none; width: 58px; text-align: right; font-weight: 600; color: #2A3C5E; font-variant-numeric: tabular-nums; }
.fan-foot { flex: none; font-size: 9.5px; line-height: 1.45; color: rgba(30, 48, 84, .55); }

/* ---------------- battery ---------------- */
.bat-dev { overflow: hidden; text-overflow: ellipsis; max-width: 200px; }
.bat-top { flex: none; display: flex; align-items: center; gap: 16px; margin-top: 2px; }
.bat-ring { position: relative; width: 104px; height: 104px; flex: none; }
.bat-ring svg { display: block; }
.ring-arc { transition: stroke-dashoffset .9s cubic-bezier(.2, .8, .2, 1); filter: drop-shadow(0 0 6px rgba(122, 226, 206, .45)); }
.bat-center { position: absolute; inset: 0; display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 2px; }
.bat-center b { font-size: 28px; font-weight: 700; line-height: 1; color: #14213A; font-variant-numeric: tabular-nums; letter-spacing: -.01em; }
.bat-center b i { font-size: 13px; font-weight: 600; font-style: normal; color: rgba(22, 38, 72, .70); margin-left: 1px; }
.bat-center span { font-size: 9.5px; letter-spacing: .08em; color: rgba(28, 44, 80, .66); }
.bat-info { flex: 1; min-width: 0; display: flex; flex-direction: column; gap: 7px; }
.bat-status { display: flex; align-items: center; gap: 6px; font-size: 14.5px; font-weight: 700; color: #14213A; white-space: nowrap; }
.bat-dot { width: 7px; height: 7px; border-radius: 50%; flex: none; }
.bat-line { display: flex; align-items: center; gap: 6px; font-size: 11px; color: rgba(28, 44, 80, .76); white-space: nowrap; overflow: hidden; }
.bat-line span { overflow: hidden; text-overflow: ellipsis; }
.bat-line .ico { color: rgba(44, 99, 214, .85); }

.bat-grid { flex: none; display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 7px; }
.btile { display: flex; flex-direction: column; gap: 2px; padding: 8px 10px; border-radius: 12px; background: rgba(24, 42, 84, .063); border: 1px solid rgba(24, 42, 84, .072); min-width: 0; }
.btile span { font-size: 9.5px; color: rgba(30, 48, 84, .66); white-space: nowrap; }
.btile b { font-size: 13px; font-weight: 600; color: #17253F; font-variant-numeric: tabular-nums; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.btile b.warm { color: #8A5E06; }

.bat-cap { flex: none; display: flex; flex-direction: column; gap: 5px; margin-top: 2px; }
.bat-cap-line { display: flex; align-items: baseline; justify-content: space-between; gap: 8px; font-size: 10.5px; color: rgba(28, 44, 80, .68); white-space: nowrap; }
.bat-cap-line b { font-size: 11px; font-weight: 600; color: #17253F; font-variant-numeric: tabular-nums; }
.bat-cap-bar { height: 5px; border-radius: 3px; background: rgba(30, 54, 110, .13); overflow: hidden; }
.bat-cap-bar i { display: block; height: 100%; border-radius: 3px; background: linear-gradient(90deg, #4C82F0, #2CBBA6); }
.bat-foot { flex: none; margin-top: auto; font-size: 9.5px; line-height: 1.45; color: rgba(30, 48, 84, .55); }

/* ---------------- autostart / driver ---------------- */
.as-row { flex: none; display: flex; align-items: center; gap: 11px; margin-top: 2px; }
.as-txt { flex: 1; min-width: 0; display: flex; flex-direction: column; gap: 2px; }
.as-title { font-size: 11.5px; font-weight: 600; color: #17253F; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.as-sub { font-size: 9.5px; line-height: 1.45; color: rgba(30, 48, 84, .62); display: -webkit-box; -webkit-line-clamp: 2; -webkit-box-orient: vertical; overflow: hidden; }
.as-path { flex: none; margin-top: auto; display: flex; align-items: center; gap: 5px; height: 24px; padding: 0 9px; border-radius: 9px; background: rgba(8, 14, 36, .3); border: 1px solid rgba(24, 42, 84, .085); font-size: 9.5px; color: rgba(28, 44, 80, .68); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.as-path .ico { flex: none; color: rgba(44, 99, 214, .8); }

.vendor { flex: none; font-size: 10px; font-weight: 700; padding: 4px 8px; border-radius: 999px; color: #091d26; background: linear-gradient(135deg, #9BF0E0, #6FD9C6); white-space: nowrap; }
.vendor.off { color: rgba(28, 44, 80, .74); background: rgba(24, 42, 84, .072); }
.dv-gpu { flex: none; font-size: 11.5px; font-weight: 600; color: #14213A; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; margin-top: 1px; }
.dv-ver { flex: none; font-size: 10.5px; color: rgba(28, 44, 80, .68); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.dv-ver b { color: #17253F; font-weight: 600; font-variant-numeric: tabular-nums; margin-left: 3px; }
.dv-btn { flex: none; width: 100%; margin-top: auto; font-weight: 600; }
.dv-note { flex: none; font-size: 9.5px; color: rgba(30, 48, 84, .56); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; text-align: center; }

/* ---------------- empty ---------------- */
.empty { flex: 1; min-height: 0; display: flex; flex-direction: column; align-items: center; justify-content: center; text-align: center; gap: 6px; padding: 0 16px; }
.empty.small { padding: 0 6px; }
.empty-ico { width: 52px; height: 52px; border-radius: 17px; display: grid; place-items: center; color: rgba(20, 33, 58, .88); background: rgba(76, 116, 226, .09); border: 1px solid rgba(76, 116, 226, .22); margin-bottom: 4px; }
.empty-title { font-size: 13px; font-weight: 600; color: rgba(20, 33, 58, .88); }
.empty-sub { font-size: 11px; line-height: 1.6; color: rgba(30, 48, 84, .66); }
.empty-temp { margin-top: 2px; padding: 4px 9px; border-radius: 8px; background: rgba(31, 174, 152, .1); font-size: 10.5px; font-weight: 600; color: rgba(18, 86, 78, .9); white-space: nowrap; }

/* ---------------- shutdown ---------------- */
.shutdown { flex: 1; min-height: 0; padding: 15px 20px 12px; display: flex; flex-direction: column; gap: 8px; overflow: hidden; }
.sd-body { flex: 1; min-height: 0; display: flex; align-items: stretch; gap: 20px; margin-top: 2px; }
.sd-cap { flex: none; font-size: 10.5px; letter-spacing: .06em; color: rgba(28, 44, 80, .68); }
.sd-state { flex: 1; min-width: 0; display: flex; flex-direction: column; gap: 4px; padding-right: 20px; border-right: 1px solid rgba(24, 42, 84, .072); }
.sd-count { flex: none; font-size: 46px; font-weight: 700; line-height: 1.08; letter-spacing: -.01em; color: rgba(22, 38, 72, .34); font-variant-numeric: tabular-nums; white-space: nowrap; margin-top: 2px; }
.sd-count.on { color: #14213A; text-shadow: 0 0 26px rgba(240, 214, 148, .32); }
.sd-when { flex: none; font-size: 11.5px; color: rgba(28, 44, 80, .72); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }

.sd-pick { flex: 1.25; min-width: 0; display: flex; flex-direction: column; gap: 8px; }
.sd-presets { flex: none; display: flex; flex-wrap: nowrap; gap: 6px; }
/* GlassButton shells: the library draws the glass pill and press physics; these rules pin size / ink. */
.preset {
  height: 30px; min-height: 30px; padding: 0 11px; border-radius: 999px; flex: none; gap: 0; white-space: nowrap;
  font-size: 11px; font-weight: 600; line-height: 1; color: rgba(22, 38, 72, .86);
  transition: color .16s ease, transform .14s ease;
}
.preset:hover:not(:disabled) { color: #0E1A30; }
.preset:active:not(:disabled) { transform: scale(.96); }
.preset.on { color: #2A2008; }
.preset.on:hover:not(:disabled) { color: #1F1604; }
.preset.on::after {
  content: ''; position: absolute; inset: 0; z-index: -1; border-radius: 999px; pointer-events: none;
  background: linear-gradient(135deg, rgba(247, 227, 174, .94), rgba(239, 203, 126, .94));
  box-shadow: 0 4px 14px rgba(240, 214, 148, .28), inset 0 1px 0 rgba(255, 255, 255, .5), inset 0 0 0 1px rgba(255, 236, 190, .6);
}
.preset:disabled { opacity: .5; cursor: default; }
.sd-stepper { flex: none; display: flex; align-items: center; gap: 5px; }
.step { width: 34px; min-width: 34px; height: 32px; min-height: 32px; padding: 0; gap: 0; border-radius: 10px; flex: none; color: rgba(22, 38, 72, .86); font-size: 11px; font-weight: 700; line-height: 1; transition: color .16s ease, transform .14s ease; font-variant-numeric: tabular-nums; }
.step:hover:not(:disabled) { color: #0E1A30; }
.step:active:not(:disabled) { transform: scale(.94); }
.step:disabled { opacity: .38; cursor: default; }
.sd-input { display: flex; align-items: center; gap: 5px; height: 32px; padding: 0 9px; border-radius: 10px; background: rgba(255, 255, 255, .66); border: 1px solid rgba(24, 42, 84, .14); margin: 0 3px; box-shadow: inset 0 1px 2px rgba(24, 42, 84, .06); }
.sd-input:focus-within { border-color: rgba(210, 152, 44, .7); box-shadow: 0 0 0 2px rgba(210, 152, 44, .16); }
.sd-input input { width: 44px; height: 26px; padding: 0; border: 0; outline: 0; background: transparent; color: #14213A; font: inherit; font-size: 15px; font-weight: 700; text-align: right; font-variant-numeric: tabular-nums; user-select: text; cursor: text; }
.sd-input span { font-size: 10.5px; color: rgba(28, 44, 80, .68); white-space: nowrap; }
.sd-range { margin-left: 6px; font-size: 9.5px; color: rgba(30, 48, 84, .58); white-space: nowrap; }

.sd-act { flex: none; width: 168px; display: flex; flex-direction: column; justify-content: center; gap: 8px; padding-left: 20px; border-left: 1px solid rgba(24, 42, 84, .072); }
.sd-start { width: 100%; font-weight: 600; }
.sd-cancel {
  height: 34px; min-height: 34px; width: 100%; padding: 0 10px; gap: 0; border-radius: 12px; flex: none; white-space: nowrap;
  font-size: 11.5px; font-weight: 600; line-height: 1; color: #C72B47;
  transition: color .16s ease, transform .14s ease, opacity .16s ease;
}
.sd-cancel:hover:not(:disabled) { color: #A81F3B; }
.sd-cancel:active:not(:disabled) { transform: scale(.97); }
.sd-cancel:disabled { cursor: default; opacity: .36; color: rgba(28, 44, 80, .5); }
.sd-foot { flex: none; display: flex; align-items: center; gap: 6px; padding-top: 8px; border-top: 1px solid rgba(24, 42, 84, .085); font-size: 10px; color: rgba(30, 48, 84, .62); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.sd-foot .ico { flex: none; color: #96670A; }
</style>
