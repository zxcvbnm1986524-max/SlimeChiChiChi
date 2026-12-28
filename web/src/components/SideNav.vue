<script setup>
import { computed, ref, watch } from 'vue'
import { GlassCard, GlassButton } from '@thegw/liquidglass-vue'
import Icon from './Icon.vue'
import slimeUrl from '../assets/slime.png'
import { PAGE_ORDER, PAGE_META, state, setPage, elevate } from '../store'
import { fmtPct, fmtBytes, fmtClock } from '../format'

const pages = PAGE_ORDER.map((k) => PAGE_META[k])
const activeIndex = computed(() => Math.max(0, PAGE_ORDER.indexOf(state.page)))

const badges = computed(() => {
  const snap = state.snapshot
  const ratio = snap ? snap.ratio : 0
  const hw = state.hw || {}
  const disk = state.disk || {}
  let diskBadge = '扫描'
  if (disk.scanning) diskBadge = '扫描中'
  else if (disk.cleaning) diskBadge = '清理中'
  else if (disk.hasScanned) diskBadge = disk.foundBytes > 0 ? fmtBytes(disk.foundBytes, 0) : '干净'
  const toolsBadge = state.shutdown && state.shutdown.active && state.shutdown.deadlineUtc ? fmtClock(state.shutdown.deadlineUtc) : '5 项'
  return {
    memory: fmtPct(ratio, 0),
    disk: diskBadge,
    hardware: hw.clock > 0 ? (hw.clock / 1000).toFixed(1) + 'G' : '实时',
    tools: toolsBadge
  }
})

// The numbers update every second, but the bars sit behind a width transition and the glass
// engine re-samples its surfaces on every frame a transition runs. Driving the bars from raw
// readings kept them animating nonstop (idle CPU pinned near a full core), so the bar lengths
// use a wide dead band and only move on a real change: RAM 3%, CPU / GPU 20 percentage points
// in 10% steps. The text values next to them stay live.
const clamp01 = (v) => Math.min(1, Math.max(0, Number(v) || 0))
const shown = ref({ ram: 0, cpu: 0, gpu: 0 })
watch(
  [
    () => (state.snapshot ? state.snapshot.ratio : 0),
    () => (state.hw && state.hw.cpu) || 0,
    () => (state.hw && state.hw.gpu) || 0
  ],
  ([r, c, g]) => {
    const s = shown.value
    const ram = Math.abs(r - s.ram) >= 0.03 ? Math.round(clamp01(r) * 100) / 100 : s.ram
    const cq = Math.round(clamp01(c / 100) * 10) / 10
    const gq = Math.round(clamp01(g / 100) * 10) / 10
    const cpu = Math.abs(cq - s.cpu) >= 0.2 ? cq : s.cpu
    const gpu = Math.abs(gq - s.gpu) >= 0.2 ? gq : s.gpu
    if (ram !== s.ram || cpu !== s.cpu || gpu !== s.gpu) shown.value = { ram, cpu, gpu }
  },
  { immediate: true }
)

const mini = computed(() => {
  const snap = state.snapshot
  const hw = state.hw || {}
  return [
    { label: 'RAM', value: snap ? fmtPct(snap.ratio, 0) : '--', ratio: shown.value.ram, color: '#3D68D8' },
    { label: 'CPU', value: Math.round(hw.cpu || 0) + '%', ratio: shown.value.cpu, color: '#2F6BE0' },
    { label: 'GPU', value: Math.round(hw.gpu || 0) + '%', ratio: shown.value.gpu, color: '#6A55E0' }
  ]
})

const mood = computed(() => {
  const snap = state.snapshot
  const ratio = snap ? snap.ratio : 0
  if (state.busy) return { color: '#4D7BD8', title: '正在大吃特吃…', sub: '请稍候片刻' }
  if (state.lastResult) return { color: '#0F9C86', title: '吃饱啦~', sub: '内存已经整理过啦' }
  if (ratio >= 0.85) return { color: '#C08A16', title: '有点撑了哦', sub: '建议整理一下内存' }
  return { color: '#0F9C86', title: '元气满满', sub: '随时守护您的电脑' }
})
</script>

<template>
  <aside class="rail-slot">
    <GlassCard class="rail" surface="hybrid" :tint="0.3">
      <div class="brand">
        <div class="brand-logo"><img :src="slimeUrl" alt="史莱姆" draggable="false" /></div>
        <div class="brand-text">
          <div class="brand-name">史莱姆吃吃吃</div>
          <div class="brand-row"><span class="ver-pill">v{{ state.version.split('.').slice(0, 2).join('.') }}</span><span class="brand-sub">吃吃内存更轻快</span></div>
        </div>
      </div>

      <div class="divider"></div>

      <nav class="nav" aria-label="页面导航">
        <div class="nav-lens" :style="{ transform: 'translate3d(0,' + activeIndex * 64 + 'px,0)' }"></div>
        <GlassButton v-for="p in pages" :key="p.key" class="nav-row" :class="{ active: state.page === p.key }"
                     size="sm" surface="frosted" :tint="0.1" :style="{ '--a': p.accent }" @click="setPage(p.key)">
          <span class="nav-ico"><Icon :name="p.icon" :size="18" /></span>
          <span class="nav-txt">
            <span class="nav-head">
              <span class="nav-title">{{ p.title }}</span>
              <span class="nav-badge">{{ badges[p.key] }}</span>
            </span>
            <span class="nav-sub">{{ p.sub }}</span>
          </span>
        </GlassButton>
      </nav>

      <div class="rail-mini">
        <div class="mini-title"><span class="live-dot"></span>实时速览</div>
        <div v-for="m in mini" :key="m.label" class="mini-row">
          <span class="mini-label">{{ m.label }}</span>
          <span class="mini-bar"><i :style="{ width: Math.min(100, Math.max(0, m.ratio * 100)) + '%', background: m.color }"></i></span>
          <span class="mini-val">{{ m.value }}</span>
        </div>
      </div>

      <div class="rail-hint">F5 立即优化 · Ctrl+1~4 切页</div>

      <div class="rail-spacer"></div>

      <div class="mood">
        <div class="mood-avatar" :style="{ '--m': mood.color }"><img :src="slimeUrl" alt="" draggable="false" /></div>
        <div class="mood-title">{{ mood.title }}</div>
        <div class="mood-sub">{{ mood.sub }}</div>
        <GlassButton v-if="state.isAdmin" class="perm ok" size="sm" surface="frosted" :tint="0.12">
          <template #icon><Icon name="shield" :size="12" :stroke="2" /></template>管理员模式
        </GlassButton>
        <GlassButton v-else class="perm warn" size="sm" surface="frosted" :tint="0.12" :disabled="state.busy" @click="elevate">
          <template #icon><Icon name="lock" :size="12" :stroke="2" /></template>标准权限 · 点此提权
        </GlassButton>
      </div>
    </GlassCard>
  </aside>
</template>

<style scoped>
.rail-slot { width: 208px; flex: none; padding: 10px 0 10px 10px; height: 100%; }
.rail {
  width: 188px; height: 100%; border-radius: 26px; padding: 16px 12px 13px;
  display: flex; flex-direction: column; overflow: hidden;
}
.brand { display: flex; align-items: center; gap: 10px; padding: 0 2px; }
.brand-logo {
  width: 44px; height: 44px; border-radius: 14px; overflow: hidden; flex: none; position: relative;
  box-shadow: 0 6px 16px rgba(24, 42, 84, .2), 0 0 0 1px rgba(255, 255, 255, .6), inset 0 1px 0 rgba(255, 255, 255, .4);
}
.brand-logo img { width: 100%; height: 100%; object-fit: cover; display: block; }
.brand-text { min-width: 0; display: flex; flex-direction: column; gap: 5px; }
.brand-name { font-size: 15px; font-weight: 700; letter-spacing: .01em; color: #14213A; white-space: nowrap; line-height: 1; }
.brand-row { display: flex; align-items: center; gap: 6px; }
.ver-pill {
  font-size: 10px; font-weight: 700; line-height: 1; padding: 3px 6px; border-radius: 8px; color: #2B4FAE;
  background: rgba(90, 130, 220, .13); border: 1px solid rgba(90, 130, 220, .32);
}
.brand-sub { font-size: 9.5px; color: rgba(30, 48, 84, .62); white-space: nowrap; }
.divider { height: 1px; margin: 13px 4px 12px; background: linear-gradient(90deg, transparent, rgba(30, 54, 110, .16), transparent); flex: none; }

.nav { position: relative; display: flex; flex-direction: column; gap: 6px; flex: none; }
.nav-lens {
  position: absolute; left: 0; top: 0; width: 100%; height: 58px; border-radius: 18px; pointer-events: none;
  background: linear-gradient(135deg, rgba(255, 255, 255, .78) 0%, rgba(224, 234, 252, .52) 52%, rgba(200, 218, 250, .34) 100%);
  border: 1px solid rgba(255, 255, 255, .9);
  box-shadow: 0 8px 20px rgba(24, 42, 84, .14), inset 0 1px 0 rgba(255, 255, 255, .8), inset 0 -1px 0 rgba(255, 255, 255, .25);
  backdrop-filter: blur(12px) saturate(145%); -webkit-backdrop-filter: blur(12px) saturate(145%);
  transition: transform .52s cubic-bezier(.3, 1.22, .38, 1);
  will-change: transform;
}
.nav-row {
  position: relative; z-index: 1; display: flex; align-items: center; justify-content: flex-start; gap: 9px; width: 100%; height: 58px;
  min-width: 0; flex: none; padding: 0 9px 0 8px; border: 0; border-radius: 18px; background: transparent; color: inherit; cursor: pointer;
  font: inherit; font-size: 13px; font-weight: 400; text-align: left; transition: transform .18s ease;
}
/* The sliding .nav-lens already draws the selected-row glass; the button's own canvas stays
   transparent so the lens and text keep their original look. */
.nav-row > :deep(canvas) { opacity: 0 !important; }
/* Row labels refresh with live data every second; skip the library's text-swap entrance so
   polling never replays an animation on the sidebar. */
.nav-row :deep([data-glass-in]), .nav-row :deep([data-glass-letter]) { animation: none !important; }
.nav-row:active { transform: scale(.975); }
.nav-row:focus-visible { outline: 2px solid rgba(47, 91, 208, .55); outline-offset: 1px; }
.nav-ico {
  width: 34px; height: 34px; border-radius: 11px; flex: none; display: grid; place-items: center;
  color: var(--a); background: color-mix(in srgb, var(--a) 15%, transparent);
  border: 1px solid color-mix(in srgb, var(--a) 30%, transparent);
  transition: background .25s ease, box-shadow .25s ease, border-color .25s ease;
}
.nav-row:hover .nav-ico { background: color-mix(in srgb, var(--a) 24%, transparent); }
.nav-row.active .nav-ico {
  background: color-mix(in srgb, var(--a) 32%, transparent); border-color: color-mix(in srgb, var(--a) 55%, transparent);
  box-shadow: 0 0 16px color-mix(in srgb, var(--a) 42%, transparent);
}
.nav-txt { flex: 1; min-width: 0; display: flex; flex-direction: column; gap: 2px; }
.nav-head { display: flex; align-items: center; justify-content: space-between; gap: 4px; }
.nav-title { font-size: 13.5px; font-weight: 600; line-height: 1.15; color: rgba(34, 52, 90, .8); white-space: nowrap; transition: color .2s ease; }
.nav-row:hover .nav-title { color: #14213A; }
.nav-row.active .nav-title { color: #0E1A30; }
.nav-badge {
  font-size: 10px; font-weight: 600; line-height: 1; padding: 3px 5px; border-radius: 7px; flex: none;
  color: rgba(28, 44, 80, .82); background: rgba(24, 42, 84, .07); font-variant-numeric: tabular-nums;
  border: 1px solid rgba(24, 42, 84, .1);
}
.nav-sub { font-size: 10px; line-height: 1.2; color: rgba(30, 48, 84, .62); white-space: nowrap; }

.rail-mini {
  margin-top: 14px; padding: 11px 11px 10px; border-radius: 16px; flex: none;
  background: rgba(24, 42, 84, .05); border: 1px solid rgba(24, 42, 84, .085);
  box-shadow: inset 0 1px 0 rgba(255, 255, 255, .55);
}
.mini-title { display: flex; align-items: center; gap: 6px; font-size: 10px; letter-spacing: .08em; color: rgba(30, 48, 84, .66); margin-bottom: 9px; }
/* Kept static on purpose: an infinite CSS animation makes the compositor commit a frame every
   vsync, which keeps every glass canvas on screen re-sampling and burns a core while idle. */
.live-dot { width: 6px; height: 6px; border-radius: 50%; background: #1FAE98; box-shadow: 0 0 7px rgba(31, 174, 152, .7); }
.mini-row { display: flex; align-items: center; gap: 7px; height: 21px; }
.mini-label { width: 26px; font-size: 10px; font-weight: 600; color: rgba(28, 44, 80, .74); letter-spacing: .03em; }
.mini-bar { flex: 1; height: 4px; border-radius: 2px; background: rgba(30, 54, 110, .14); overflow: hidden; }
.mini-bar i { display: block; height: 100%; border-radius: 2px; transition: width .5s cubic-bezier(.2, .8, .2, 1); box-shadow: 0 0 7px rgba(61, 104, 216, .35); }
.mini-val { width: 32px; text-align: right; font-size: 10.5px; font-weight: 600; color: #17253F; font-variant-numeric: tabular-nums; }

.rail-hint { margin-top: 12px; text-align: center; font-size: 9.5px; color: rgba(30, 48, 84, .52); letter-spacing: .01em; flex: none; }
.rail-spacer { flex: 1; min-height: 8px; }

.mood {
  flex: none; padding: 12px 8px 10px; border-radius: 18px; text-align: center;
  background: linear-gradient(180deg, rgba(255, 255, 255, .5), rgba(255, 255, 255, .22));
  border: 1px solid rgba(24, 42, 84, .09); box-shadow: inset 0 1px 0 rgba(255, 255, 255, .6);
}
.mood-avatar {
  width: 52px; height: 52px; border-radius: 17px; overflow: hidden; margin: 0 auto 8px; position: relative;
  box-shadow: 0 0 20px color-mix(in srgb, var(--m) 34%, transparent), 0 0 0 1.5px color-mix(in srgb, var(--m) 50%, transparent),
             0 6px 14px rgba(24, 42, 84, .18);
  transition: box-shadow .4s ease;
}
.mood-avatar img { width: 100%; height: 100%; object-fit: cover; display: block; }
.mood-title { font-size: 12.5px; font-weight: 600; color: #14213A; line-height: 1.3; }
.mood-sub { font-size: 10px; color: rgba(30, 48, 84, .62); margin-top: 2px; }
.perm {
  margin-top: 10px; height: 28px; min-height: 28px; max-width: 100%; padding: 0 10px; border-radius: 14px; display: inline-flex; align-items: center; justify-content: center; gap: 4px;
  flex: none; font: inherit; font-size: 10.5px; font-weight: 600; line-height: 1; white-space: nowrap; cursor: default;
  transition: color .2s ease, transform .15s ease;
}
.perm.ok { color: #0A8574; }
.perm.warn { color: #96670A; cursor: pointer; }
.perm.warn:hover { color: #7A5204; }
.perm.warn:active { transform: scale(.96); }
.perm:disabled { opacity: .55; cursor: default; }
</style>
