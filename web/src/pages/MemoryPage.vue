<script setup>
import { computed, ref, watch } from 'vue'
import { GlassCard, GlassButton, GlassSwitch } from '@thegw/liquidglass-vue'
import Icon from '../components/Icon.vue'
import { state, optimize, toggleDeep, toggleRememberAdmin, elevate } from '../store'
import { fmtBytes, fmtDelta, fmtPct, fmtWhen, fmtSeconds } from '../format'

const MB = 1024 * 1024
const R = 82
const CIRC = 2 * Math.PI * R

const snap = computed(() => state.snapshot || { total: 0, avail: 0, used: 0, ratio: 0, commit: 0, commitLimit: 0, cache: 0 })
const ratio = computed(() => Math.min(1, Math.max(0, snap.value.ratio || 0)))
const commitRatio = computed(() => {
  const s = snap.value
  return s.commitLimit > 0 ? Math.min(1, Math.max(0, s.commit / s.commitLimit)) : 0
})

// The snapshot is pushed every second, and a running CSS transition makes the glass engine
// re-sample its surfaces on every frame it runs. Feeding each push straight into the arc / bar
// widths therefore kept a transition alive almost permanently (~50% of a CPU core while idle).
// The arc and bars now follow a "settled" ratio that only moves when the reading has really
// changed (dead band: 3% of RAM, 4% of commit); the numbers in the text keep updating live.
const SETTLE_RAM = 0.03
const SETTLE_COMMIT = 0.04
const shown = ref({ ram: 0, commit: 0 })
watch([ratio, commitRatio], ([r, c]) => {
  const s = shown.value
  const ram = Math.abs(r - s.ram) >= SETTLE_RAM ? Math.round(r * 100) / 100 : s.ram
  const commit = Math.abs(c - s.commit) >= SETTLE_COMMIT ? Math.round(c * 100) / 100 : s.commit
  if (ram !== s.ram || commit !== s.commit) shown.value = { ram, commit }
}, { immediate: true })

const dash = computed(() => CIRC * (1 - shown.value.ram))
const barPct = (v, settled) => Math.min(100, Math.max(0, Math.round((settled ? shown.value[v] : v) * 100))) + '%'

function splitBytes(bytes, digits) {
  const v = Math.abs(Number(bytes) || 0)
  if (v >= 1024 * MB) return { v: (v / 1024 / MB).toFixed(digits == null ? 1 : digits), u: 'GB' }
  if (v >= MB) return { v: (v / MB).toFixed(digits == null ? 0 : digits), u: 'MB' }
  return { v: (v / 1024).toFixed(0), u: 'KB' }
}

function gb(bytes, digits) {
  const s = splitBytes(bytes, digits)
  return s.v + ' ' + s.u
}

const used = computed(() => splitBytes(snap.value.used, 1))
const total = computed(() => gb(snap.value.total, 1))
const pct = computed(() => fmtPct(ratio.value, 0))

const tone = computed(() => {
  const r = ratio.value
  if (r >= 0.88) return { key: 'crit', text: '内存紧张' }
  if (r >= 0.75) return { key: 'high', text: '内存偏高' }
  if (r >= 0.55) return { key: 'mid', text: '运行平稳' }
  return { key: 'low', text: '内存充足' }
})

const tiles = computed(() => {
  const s = snap.value
  const commitRatio = s.commitLimit > 0 ? s.commit / s.commitLimit : 0
  return [
    { key: 'used', label: '已用内存', color: '#2F5BD0', value: used.value.v, unit: used.value.u, sub: '占总容量 ' + pct.value, bar: 'ram' },
    { key: 'avail', label: '可用内存', color: '#0B8A78', value: splitBytes(s.avail, 1).v, unit: splitBytes(s.avail, 1).u, sub: '可随时分配给新任务' },
    { key: 'commit', label: '已提交内存', color: '#5A46D0', value: splitBytes(s.commit, 1).v, unit: splitBytes(s.commit, 1).u, sub: '上限 ' + gb(s.commitLimit, 1), bar: 'commit' },
    { key: 'cache', label: '系统缓存', color: '#A06C08', value: splitBytes(s.cache, 1).v, unit: splitBytes(s.cache, 1).u, sub: '待机列表与缓存页' }
  ]
})

const deepSub = computed(() => {
  if (!state.isAdmin) return '清理系统缓存与待机列表，需要管理员权限'
  if (state.deep) return '已开启：整理工作集 + 清理系统缓存，首次启动应用可能稍慢'
  return '已关闭：只整理应用工作集，不清理系统缓存'
})

const visibleHistory = computed(() => state.history.slice(0, 8))

function deltaTone(delta) {
  const d = Number(delta) || 0
  if (d >= 8 * MB) return 'up'
  if (d <= -8 * MB) return 'down'
  return 'flat'
}
function deltaText(delta) {
  const d = Number(delta) || 0
  if (d >= 8 * MB) return '增加 ' + fmtBytes(d, 0)
  if (d <= -8 * MB) return '暂时减少 ' + fmtBytes(-d, 0)
  return '基本持平'
}

const result = computed(() => state.lastResult)
const resultTone = computed(() => deltaTone(result.value ? result.value.availDelta : 0))

function onDeepToggle() { toggleDeep() }
</script>

<template>
  <div class="page mem-page">
    <!-- ======================= hero ======================= -->
    <GlassCard class="p-card hero" surface="clear" :tint="0.14">
      <div class="gauge">
        <svg viewBox="0 0 200 200" width="192" height="192" aria-hidden="true">
          <defs>
            <linearGradient id="memGauge" x1="0" y1="0" x2="1" y2="1">
              <stop offset="0" stop-color="#3F72E8" />
              <stop offset=".42" stop-color="#6E95EE" />
              <stop offset=".74" stop-color="#7B69E6" />
              <stop offset="1" stop-color="#22B09B" />
            </linearGradient>
            <radialGradient id="memGlow" cx=".5" cy=".5" r=".5">
              <stop offset="0" stop-color="rgba(150,180,255,.26)" />
              <stop offset=".7" stop-color="rgba(150,180,255,.07)" />
              <stop offset="1" stop-color="rgba(150,180,255,0)" />
            </radialGradient>
          </defs>
          <circle cx="100" cy="100" r="92" fill="url(#memGlow)" />
          <circle cx="100" cy="100" :r="R" fill="none" stroke="rgba(30,54,110,.15)" stroke-width="13" />
          <circle class="gauge-arc" cx="100" cy="100" :r="R" fill="none" stroke="url(#memGauge)" stroke-width="13"
                  stroke-linecap="round" :stroke-dasharray="CIRC" :stroke-dashoffset="dash" transform="rotate(-90 100 100)" />
          <circle cx="100" cy="100" r="72" fill="none" stroke="rgba(30,54,110,.10)" stroke-width="1" />
        </svg>
        <div class="gauge-center">
          <div class="gauge-pct">{{ pct }}</div>
          <div class="gauge-label">内存占用</div>
          <div class="gauge-tone" :class="tone.key">{{ tone.text }}</div>
        </div>
      </div>

      <div class="hero-mid">
        <div class="eyebrow"><span class="eyebrow-dot"></span>内存状态<span class="eyebrow-sep">·</span>实时数据</div>
        <div class="big">
          <span class="big-num">{{ used.v }}</span>
          <span class="big-unit">{{ used.u }} 已用</span>
          <span class="big-total">/ {{ total }} 总容量</span>
        </div>
        <div class="hero-chips">
          <span class="chip">可用<b>{{ gb(snap.avail, 1) }}</b></span>
          <span class="chip">已提交<b>{{ gb(snap.commit, 1) }} / {{ gb(snap.commitLimit, 1) }}</b></span>
        </div>
        <div class="deep-row" :class="{ locked: !state.isAdmin }">
          <GlassSwitch :model-value="state.deep" theme="light" size="md" label="" :disabled="state.busy" @update:model-value="onDeepToggle" />
          <div class="deep-txt">
            <div class="deep-title">
              深度清理
              <span class="deep-tag">Ctrl+D</span>
              <span v-if="!state.isAdmin" class="deep-lock"><Icon name="lock" :size="11" :stroke="2" />需要管理员</span>
            </div>
            <div class="deep-sub">{{ deepSub }}</div>
          </div>
        </div>
      </div>

      <div class="hero-act">
        <GlassButton class="opt-btn" surface="liquid" size="xl" icon-position="start" :disabled="state.busy" @click="optimize">
          <template #icon><Icon :name="state.busy ? 'refresh' : 'bolt'" morph-key="mem-opt" :size="20" :stroke="2" :class="{ spinning: state.busy }" /></template>
          {{ state.busy ? '正在整理…' : '立即优化' }}
        </GlassButton>
        <div class="act-sub">{{ state.busy ? '史莱姆正在帮您整理闲置内存' : '不结束应用，也不删除任何文件' }}</div>
        <GlassButton v-if="!state.isAdmin" class="elev-btn" size="sm" icon-position="start" :pull="false" :swell="false" :disabled="state.busy" @click="elevate">
          <template #icon><Icon name="shield" :size="14" /></template>
          以管理员身份重启
        </GlassButton>
        <GlassButton v-else class="remember-pill" :class="{ on: state.rememberAdmin }" size="sm" surface="frosted" :tint="0.1" icon-position="start" :pull="false" :swell="false" :disabled="state.busy" @click="toggleRememberAdmin">
          <template #icon><Icon :name="state.rememberAdmin ? 'shield' : 'lock'" morph-key="mem-remember" :size="14" :stroke="2" /></template>
          {{ state.rememberAdmin ? '管理员模式已记住 · 点此关闭' : '记住管理员模式（下次免授权）' }}
        </GlassButton>
      </div>
    </GlassCard>

    <!-- ======================= tiles ======================= -->
    <div class="tiles">
      <GlassCard v-for="t in tiles" :key="t.key" class="p-card tile" surface="clear" :tint="0.12">
        <div class="tile-head"><span class="tile-dot" :style="{ background: t.color, boxShadow: '0 0 8px ' + t.color }"></span>{{ t.label }}</div>
        <div class="tile-val">{{ t.value }}<span class="tile-unit">{{ t.unit }}</span></div>
        <div class="tile-sub">{{ t.sub }}</div>
        <div v-if="t.bar != null" class="tile-bar"><i :style="{ width: barPct(t.bar, true), background: 'linear-gradient(90deg,' + t.color + '88,' + t.color + ')' }"></i></div>
      </GlassCard>
    </div>

    <!-- ======================= bottom ======================= -->
    <div class="bottom">
      <GlassCard class="p-card panel history" surface="hybrid" :tint="0.28">
        <div class="p-head">
          <span class="p-title"><Icon name="history" :size="16" />优化记录</span>
          <span class="p-note">已保存 {{ state.history.length }} / 20 次 · 仅保存在本机</span>
        </div>
        <div v-if="visibleHistory.length" class="h-list scroll-y">
          <div v-for="(e, i) in visibleHistory" :key="i + '-' + e.ts" class="h-row">
            <span class="h-time">{{ fmtWhen(e.ts) }}</span>
            <span class="h-mode" :class="{ deep: e.deep }">{{ e.deep ? '深度清理' : '轻量整理' }}</span>
            <span class="h-delta" :class="deltaTone(e.delta)">{{ deltaText(e.delta) }}</span>
            <span class="h-meta">{{ e.processes }} 进程 · {{ fmtSeconds(e.seconds) }}</span>
          </div>
        </div>
        <div v-else class="empty">
          <div class="empty-ico"><Icon name="history" :size="22" /></div>
          <div class="empty-title">还没有优化记录</div>
          <div class="empty-sub">按 F5 或点击「立即优化」，看看实际可用内存的变化。</div>
        </div>
      </GlassCard>

      <GlassCard class="p-card panel result" surface="hybrid" :tint="0.28">
        <div class="p-head">
          <span class="p-title"><Icon name="sparkle" :size="16" />本次优化</span>
          <span v-if="result" class="p-note">{{ result.deep ? '深度清理' : '轻量整理' }}<template v-if="result.simulated"> · 模拟结果</template></span>
          <span v-else class="p-note">整理后显示实际测量</span>
        </div>

        <template v-if="result">
          <div class="res-big" :class="resultTone">
            <span class="res-delta">{{ fmtDelta(result.availDelta) }}</span>
            <span class="res-cap">实际可用内存变化</span>
          </div>
          <div class="res-stats">
            <div><b>{{ result.processes }}</b><span>整理进程</span></div>
            <div><b>{{ gb(result.trimmed, 0) }}</b><span>工作集减少</span></div>
            <div><b>{{ fmtSeconds(result.seconds) }}</b><span>耗时</span></div>
            <div><b>{{ result.failed }}</b><span>已跳过</span></div>
          </div>
          <div class="res-steps">
            <div v-for="(s, i) in result.steps.slice(0, 3)" :key="i" class="res-step" :class="{ bad: !s.ok }">
              <span class="res-step-ico"><Icon :name="s.ok ? 'check' : 'warn'" :size="12" :stroke="2.2" /></span>
              <span class="res-step-name">{{ s.name }}</span>
              <span class="res-step-detail">{{ s.detail }}</span>
            </div>
          </div>
        </template>
        <div v-else class="res-idle">
          <div class="res-idle-orb"><Icon name="bolt" :size="26" :stroke="1.6" /></div>
          <div class="res-idle-title">{{ state.busy ? '正在整理闲置工作集…' : '等待一次整理' }}</div>
          <div class="res-idle-sub">{{ state.busy ? '不会关闭应用，也不会删除任何文件。' : '整理只释放闲置的工作集，不会结束任何应用。' }}</div>
          <div class="res-tip"><Icon name="sparkle" :size="13" />优化是缓解，不是扩容；关闭不用的应用效果更直接。</div>
        </div>
      </GlassCard>
    </div>
  </div>
</template>

<style scoped>
.mem-page { height: 100%; }

/* ---------------- hero ---------------- */
.hero { flex: none; height: 264px; padding: 20px 24px 20px 22px; display: flex; align-items: center; gap: 22px; }
.gauge { position: relative; width: 196px; height: 196px; flex: none; }
.gauge svg { display: block; overflow: visible; }
.gauge-arc { transition: stroke-dashoffset .9s cubic-bezier(.2, .8, .2, 1); filter: drop-shadow(0 0 7px rgba(150, 180, 255, .55)); }
.gauge-center { position: absolute; inset: 0; display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 2px; }
.gauge-pct { font-size: 42px; font-weight: 700; line-height: 1; letter-spacing: -.02em; color: #14213A; font-variant-numeric: tabular-nums; text-shadow: 0 2px 16px rgba(120, 160, 255, .22); }
.gauge-label { font-size: 11px; letter-spacing: .14em; color: rgba(28, 44, 80, .72); margin-top: 4px; }
.gauge-tone { font-size: 10.5px; font-weight: 600; padding: 2px 9px; border-radius: 999px; margin-top: 5px; }
.gauge-tone.low { color: #0A8574; background: rgba(31, 174, 152, .13); }
.gauge-tone.mid { color: #2B4FAE; background: rgba(76, 116, 226, .12); }
.gauge-tone.high { color: #8A5E06; background: rgba(210, 152, 44, .15); }
.gauge-tone.crit { color: #C72B47; background: rgba(224, 69, 92, .13); }

.hero-mid { flex: 1; min-width: 0; display: flex; flex-direction: column; gap: 9px; }
.eyebrow { display: flex; align-items: center; gap: 7px; font-size: 11px; letter-spacing: .12em; color: rgba(28, 44, 80, .74); }
.eyebrow-dot { width: 6px; height: 6px; border-radius: 50%; background: #1FAE98; box-shadow: 0 0 8px rgba(31, 174, 152, .6); }
.eyebrow-sep { opacity: .5; }
.big { display: flex; align-items: baseline; gap: 7px; white-space: nowrap; }
.big-num { font-size: 44px; font-weight: 700; line-height: 1; letter-spacing: -.015em; color: #14213A; font-variant-numeric: tabular-nums; text-shadow: 0 4px 20px rgba(90, 130, 255, .16); }
.big-unit { font-size: 15px; font-weight: 600; color: rgba(22, 38, 72, .86); }
.big-total { font-size: 12px; color: rgba(30, 48, 84, .64); margin-left: 4px; }
.hero-chips { display: flex; gap: 8px; flex-wrap: wrap; }
.chip { font-size: 11.5px; color: rgba(28, 44, 80, .76); padding: 5px 11px; border-radius: 999px; background: rgba(24, 42, 84, .07); border: 1px solid rgba(24, 42, 84, .11); white-space: nowrap; }
.chip b { color: #17253F; font-weight: 600; font-variant-numeric: tabular-nums; margin-left: 5px; }

.deep-row { margin-top: 3px; display: flex; align-items: center; gap: 12px; padding: 9px 13px 9px 10px; border-radius: 16px; width: fit-content; max-width: 100%; background: rgba(24, 42, 84, .085); border: 1px solid rgba(24, 42, 84, .1); box-shadow: inset 0 1px 0 rgba(255, 255, 255, .55); }
.deep-txt { min-width: 0; }
.deep-title { display: flex; align-items: center; gap: 6px; font-size: 12.5px; font-weight: 600; color: #17253F; white-space: nowrap; }
.deep-tag { font-size: 9.5px; font-weight: 600; color: rgba(28, 44, 80, .72); padding: 2px 5px; border-radius: 6px; background: rgba(24, 42, 84, .08); border: 1px solid rgba(24, 42, 84, .12); letter-spacing: .02em; }
.deep-lock { display: inline-flex; align-items: center; gap: 3px; font-size: 10px; font-weight: 600; color: #8A5E06; padding: 2px 6px; border-radius: 6px; background: rgba(210, 152, 44, .15); border: 1px solid rgba(210, 152, 44, .38); }
.deep-sub { font-size: 10.5px; color: rgba(30, 48, 84, .66); margin-top: 3px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.deep-row.locked :deep(.lgv-switch), .deep-row.locked :deep([data-glass-host]) { opacity: .72; }

.hero-act { flex: none; width: 240px; display: flex; flex-direction: column; align-items: center; gap: 9px; }
.opt-btn { min-width: 170px; font-weight: 600; }
.act-sub { font-size: 10.5px; color: rgba(30, 48, 84, .66); text-align: center; min-height: 15px; }
/* Official GlassButton keeps its own size, padding and glass canvas; only the remembered state changes the text colour. */
.remember-pill { transition: color .2s ease; }
.remember-pill.on { color: #0A8574; }
.remember-pill.on:hover:not(:disabled) { color: #07695C; }
.spinning { animation: spin 1s linear infinite; }
@keyframes spin { to { transform: rotate(360deg); } }

/* ---------------- tiles ---------------- */
.tiles { flex: none; display: grid; grid-template-columns: repeat(4, 1fr); gap: 14px; height: 108px; }
.tile { padding: 14px 16px 12px; position: relative; overflow: hidden; display: flex; flex-direction: column; }
.tile-head { display: flex; align-items: center; gap: 6px; font-size: 11px; letter-spacing: .06em; color: rgba(28, 44, 80, .74); }
.tile-dot { width: 6px; height: 6px; border-radius: 50%; flex: none; }
.tile-val { font-size: 25px; font-weight: 700; line-height: 1.15; color: #14213A; margin-top: 5px; font-variant-numeric: tabular-nums; letter-spacing: -.01em; white-space: nowrap; }
.tile-unit { font-size: 12px; font-weight: 600; color: rgba(22, 38, 72, .72); margin-left: 4px; letter-spacing: 0; }
.tile-sub { font-size: 10.5px; color: rgba(30, 48, 84, .62); margin-top: 2px; white-space: nowrap; }
.tile-bar { position: absolute; left: 16px; right: 16px; bottom: 8px; height: 3px; border-radius: 2px; background: rgba(30, 54, 110, .14); overflow: hidden; }
.tile-bar i { display: block; height: 100%; border-radius: 2px; transition: width .7s cubic-bezier(.2, .8, .2, 1); }

/* ---------------- bottom ---------------- */
.bottom { flex: 1; min-height: 0; display: grid; grid-template-columns: 1.22fr 1fr; gap: 14px; }
.panel { padding: 16px 18px 14px; display: flex; flex-direction: column; min-height: 0; }

.h-list { margin-top: 9px; flex: 1; min-height: 0; padding-right: 4px; }
.h-row { display: flex; align-items: center; gap: 8px; height: 36px; border-bottom: 1px solid rgba(24, 42, 84, .08); font-size: 11.5px; white-space: nowrap; }
.h-row:last-child { border-bottom: 0; }
.h-time { width: 84px; flex: none; color: rgba(28, 44, 80, .74); font-variant-numeric: tabular-nums; }
.h-mode { flex: none; font-size: 10px; font-weight: 600; padding: 2px 7px; border-radius: 999px; color: #2B4FAE; background: rgba(76, 116, 226, .11); border: 1px solid rgba(76, 116, 226, .26); }
.h-mode.deep { color: #8A5E06; background: rgba(210, 152, 44, .14); border-color: rgba(210, 152, 44, .38); }
.h-delta { flex: 1; min-width: 0; font-weight: 600; font-variant-numeric: tabular-nums; overflow: hidden; text-overflow: ellipsis; }
.h-delta.up { color: #0A8574; }
.h-delta.down { color: #C72B47; }
.h-delta.flat { color: rgba(28, 44, 80, .72); }
.h-meta { flex: none; color: rgba(30, 48, 84, .62); font-size: 11px; font-variant-numeric: tabular-nums; }

.empty { flex: 1; display: flex; flex-direction: column; align-items: center; justify-content: center; text-align: center; gap: 6px; }
.empty-ico { width: 46px; height: 46px; border-radius: 15px; display: grid; place-items: center; color: #2C63D6; background: rgba(76, 116, 226, .09); border: 1px solid rgba(76, 116, 226, .2); margin-bottom: 2px; }
.empty-title { font-size: 13px; font-weight: 600; color: rgba(20, 33, 58, .86); }
.empty-sub { font-size: 11px; color: rgba(30, 48, 84, .64); }

.res-big { display: flex; align-items: baseline; gap: 10px; margin-top: 12px; }
.res-delta { font-size: 34px; font-weight: 700; line-height: 1; letter-spacing: -.01em; font-variant-numeric: tabular-nums; }
.res-big.up .res-delta { color: #0A8574; text-shadow: 0 0 20px rgba(31, 174, 152, .25); }
.res-big.down .res-delta { color: #C72B47; }
.res-big.flat .res-delta { color: #2A3C5E; }
.res-cap { font-size: 11.5px; color: rgba(28, 44, 80, .72); }
.res-stats { display: grid; grid-template-columns: repeat(4, auto); justify-content: space-between; gap: 6px; margin-top: 13px; padding: 9px 12px; border-radius: 14px; background: rgba(24, 42, 84, .07); border: 1px solid rgba(24, 42, 84, .09); }
.res-stats div { display: flex; flex-direction: column; gap: 1px; }
.res-stats b { font-size: 13px; font-weight: 600; color: #17253F; font-variant-numeric: tabular-nums; white-space: nowrap; }
.res-stats span { font-size: 10px; color: rgba(30, 48, 84, .64); white-space: nowrap; }
.res-steps { margin-top: 10px; display: flex; flex-direction: column; gap: 6px; min-height: 0; overflow: hidden; }
.res-step { display: flex; align-items: center; gap: 7px; font-size: 11px; white-space: nowrap; }
.res-step-ico { width: 18px; height: 18px; border-radius: 50%; flex: none; display: grid; place-items: center; color: #0A8574; background: rgba(31, 174, 152, .14); }
.res-step.bad .res-step-ico { color: #C72B47; background: rgba(224, 69, 92, .14); }
.res-step-name { flex: none; font-weight: 600; color: rgba(20, 33, 58, .88); }
.res-step-detail { flex: 1; min-width: 0; color: rgba(30, 48, 84, .66); overflow: hidden; text-overflow: ellipsis; }

.res-idle { flex: 1; display: flex; flex-direction: column; align-items: center; justify-content: center; text-align: center; gap: 5px; }
.res-idle-orb { width: 54px; height: 54px; border-radius: 50%; display: grid; place-items: center; color: #2B4FAE; margin-bottom: 4px;
  background: radial-gradient(circle at 34% 28%, rgba(255, 255, 255, .92), rgba(126, 170, 255, .26) 55%, rgba(126, 170, 255, .1));
  border: 1px solid rgba(110, 149, 238, .42); box-shadow: 0 0 24px rgba(76, 130, 240, .2), inset 0 1px 0 rgba(255, 255, 255, .7); }
.res-idle-title { font-size: 13px; font-weight: 600; color: rgba(20, 33, 58, .88); }
.res-idle-sub { font-size: 11px; color: rgba(30, 48, 84, .66); }
.res-tip { margin-top: 8px; display: inline-flex; align-items: center; gap: 6px; font-size: 10.5px; color: #8A5E06; padding: 5px 11px; border-radius: 999px; background: rgba(210, 152, 44, .11); border: 1px solid rgba(210, 152, 44, .3); white-space: nowrap; }
</style>
