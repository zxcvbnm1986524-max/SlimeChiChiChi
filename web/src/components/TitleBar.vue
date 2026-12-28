<script setup>
import { computed } from 'vue'
import { GlassButton } from '@thegw/liquidglass-vue'
import Icon from './Icon.vue'
import { PAGE_META, state, dragWindow, minimizeWindow, closeWindow } from '../store'

const meta = computed(() => PAGE_META[state.page] || PAGE_META.memory)

function onDown(e) {
  if (e.button !== 0) return
  if (e.target && e.target.closest && e.target.closest('button')) return
  dragWindow()
}
</script>

<template>
  <header class="titlebar" @mousedown="onDown">
    <div class="crumb">
      <span class="crumb-root">工作台</span>
      <span class="crumb-sep">/</span>
      <span class="crumb-cur">{{ meta.title }}</span>
      <span v-if="state.simulated" class="demo-chip">演示数据</span>
    </div>
    <div class="tb-right">
      <div class="hint-pill">F5 立即优化<span class="hint-dot">·</span>Ctrl+1~4 切换页面</div>
      <GlassButton class="win-btn" size="sm" surface="frosted" :tint="0.18" title="最小化" aria-label="最小化" @click.stop="minimizeWindow">
        <template #icon><Icon name="min" :size="15" :stroke="2" /></template>
      </GlassButton>
      <GlassButton class="win-btn close" size="sm" surface="frosted" :tint="0.18" title="关闭" aria-label="关闭" @click.stop="closeWindow">
        <template #icon><Icon name="close" :size="14" :stroke="2" /></template>
      </GlassButton>
    </div>
  </header>
</template>

<style scoped>
.titlebar {
  height: 52px;
  flex: none;
  display: flex;
  align-items: center;
  justify-content: space-between;
  padding: 12px 8px 0 24px;
  position: relative;
  z-index: 5;
}
.crumb { display: flex; align-items: center; gap: 9px; font-size: 13px; letter-spacing: .02em; }
.crumb-root { color: rgba(30, 48, 84, .62); }
.crumb-sep { color: rgba(30, 54, 110, .4); }
.crumb-cur { color: #14213A; font-weight: 600; }
.demo-chip {
  margin-left: 4px; padding: 2px 8px; border-radius: 999px; font-size: 10.5px; color: #8A5E06;
  background: rgba(224, 176, 80, .16); border: 1px solid rgba(224, 176, 80, .45);
}
.tb-right { display: flex; align-items: center; gap: 8px; }
.hint-pill {
  height: 26px; display: flex; align-items: center; gap: 7px; padding: 0 14px; margin-right: 10px;
  border-radius: 13px; font-size: 11px; color: rgba(28, 44, 80, .74); white-space: nowrap;
  background: rgba(24, 42, 84, .06); border: 1px solid rgba(24, 42, 84, .11);
  box-shadow: inset 0 1px 0 rgba(255, 255, 255, .55);
}
.hint-dot { opacity: .55; }
/* GlassButton circles: the library draws the glass pill, these rules pin the 30px size. */
.win-btn {
  width: 30px; height: 30px; min-width: 30px; padding: 0; gap: 0; flex: none; margin: 0 3px;
  border-radius: 50%; color: #17253F; font-size: 0; line-height: 0;
}
.win-btn:hover { color: #0E1A30; }
.win-btn.close:hover { color: #FFF3F0; }
.win-btn.close:hover::after {
  content: ''; position: absolute; inset: -1px; border-radius: 50%; pointer-events: none;
  background: linear-gradient(180deg, rgba(255, 122, 112, .94), rgba(226, 62, 70, .96));
  box-shadow: 0 0 16px rgba(255, 90, 80, .45), inset 0 1px 0 rgba(255, 255, 255, .35);
}
.win-btn.close:hover :deep(svg) { position: relative; z-index: 1; }
.win-btn:active { transform: scale(.92); }
</style>
