<script setup>
import { computed, onBeforeUnmount, onMounted, reactive, watch } from 'vue'
import { GlassCard } from '@thegw/liquidglass-vue'
import SideNav from './components/SideNav.vue'
import TitleBar from './components/TitleBar.vue'
import ToastHost from './components/ToastHost.vue'
import MemoryPage from './pages/MemoryPage.vue'
import DiskPage from './pages/DiskPage.vue'
import HardwarePage from './pages/HardwarePage.vue'
import ToolsPage from './pages/ToolsPage.vue'
import { PAGE_ORDER, state, initStore, setPage, optimize, toggleDeep } from './store'
import { wallpaperPalette } from './theme'

const PAGES = [
  { key: 'memory', comp: MemoryPage },
  { key: 'disk', comp: DiskPage },
  { key: 'hardware', comp: HardwarePage },
  { key: 'tools', comp: ToolsPage }
]

// Wallpaper colours follow the Windows theme (dark twilight / light "morning") and accent
// colour; geometry never changes, so only colours swap when the theme event arrives.
const pal = computed(() => wallpaperPalette(state.sysTheme))

// Inactive pages keep their last rendered glass canvases but stay frozen, so they never
// repaint in the background while data updates arrive. Waking a page's glass costs a
// synchronous re-sample of ~20 canvases; doing that in the click handler would hold the
// first frame of the new page back. Instead the new page is shown first (its DOM is
// already live, and its canvases still hold the previous rendering), then the glass is
// thawed on the following frame so it refreshes in place.
const frozen = reactive({ memory: false, disk: true, hardware: true, tools: true })
let thawRaf = 0
watch(
  () => state.page,
  (next, prev) => {
    if (thawRaf) cancelAnimationFrame(thawRaf)
    if (prev && prev !== next) frozen[prev] = true
    if (!next) return
    frozen[next] = true
    thawRaf = requestAnimationFrame(() => {
      thawRaf = requestAnimationFrame(() => {
        thawRaf = 0
        frozen[next] = false
      })
    })
  },
  { immediate: true }
)
onBeforeUnmount(() => { if (thawRaf) cancelAnimationFrame(thawRaf) })

function onKey(e) {
  if (e.isComposing) return
  const tag = e.target && e.target.tagName ? e.target.tagName.toUpperCase() : ''
  const typing = tag === 'INPUT' || tag === 'TEXTAREA' || (e.target && e.target.isContentEditable)
  if (e.key === 'F5' && !e.ctrlKey && !e.altKey) {
    e.preventDefault()
    optimize()
    return
  }
  if (e.ctrlKey && !e.altKey && !e.shiftKey && !typing) {
    const k = String(e.key || '').toLowerCase()
    if (k === 'd') { e.preventDefault(); toggleDeep(); return }
    if (k >= '1' && k <= '4' && k.length === 1) { e.preventDefault(); setPage(PAGE_ORDER[Number(k) - 1]) }
  }
}

onMounted(() => {
  window.addEventListener('keydown', onKey)
  initStore()
})
onBeforeUnmount(() => window.removeEventListener('keydown', onKey))
</script>

<template>
  <div class="app" :class="{ closing: state.closing, live: pal.live }" :style="{ background: pal.appBg }">
    <!-- slime-twilight wallpaper: colour pools, caustic light, droplets. Static on purpose, so
         the glass engine only re-samples when the page changes or the system theme changes. -->
    <div class="wallpaper" aria-hidden="true" :style="{ background: pal.base }">
      <div v-for="(p, i) in pal.pools" :key="i" class="pool" :style="p"></div>
      <div class="scrim" :style="{ background: pal.scrim }"></div>
      <div class="caustic" style="left:-90px;top:268px;width:1360px;height:74px;transform:rotate(-19deg);"></div>
      <div class="caustic" style="left:520px;top:560px;width:780px;height:46px;transform:rotate(-15deg);opacity:.75;"></div>
      <div class="caustic" style="left:20px;top:604px;width:700px;height:40px;transform:rotate(-24deg);opacity:.55;"></div>
      <div class="drop" style="left:1009px;top:155px;width:26px;height:26px;"></div>
      <div class="drop" style="left:1173px;top:315px;width:14px;height:14px;opacity:.8;"></div>
      <div class="drop" style="left:76px;top:204px;width:20px;height:20px;opacity:.8;"></div>
      <div class="drop" style="left:1127px;top:731px;width:18px;height:18px;opacity:.8;"></div>
      <div class="drop" style="left:1107px;top:587px;width:10px;height:10px;opacity:.7;"></div>
      <div class="drop" style="left:606px;top:54px;width:12px;height:12px;opacity:.7;"></div>
      <div class="drop" style="left:39px;top:695px;width:11px;height:11px;opacity:.7;"></div>
      <div class="drop" style="left:471px;top:737px;width:10px;height:10px;opacity:.66;"></div>
      <div class="vignette" :style="{ background: pal.vignette }"></div>
    </div>

    <div class="shell">
      <SideNav />
      <main class="main">
        <TitleBar />
        <!-- One persistent glass card forms the page backdrop (same hybrid GlassCard as the
             library website). It never leaves, so switching pages cannot flash the bare
             wallpaper. All four pages stay laid out inside it; inactive ones are hidden with
             visibility and data-glass-frozen, so their canvases never repaint while hidden.
             The active page is frozen too for the first painted frame after a switch. -->
        <GlassCard class="stage-card" surface="hybrid" :tint="0.2">
          <div class="stage">
            <div v-for="p in PAGES" :key="p.key" class="page-slot" :class="{ active: state.page === p.key }"
                 :data-glass-frozen="frozen[p.key] ? 'true' : null" :aria-hidden="state.page === p.key ? null : 'true'">
              <component :is="p.comp" />
            </div>
          </div>
        </GlassCard>
      </main>
    </div>

    <ToastHost />
  </div>
</template>
