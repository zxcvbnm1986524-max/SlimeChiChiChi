<script setup>
import Icon from './Icon.vue'
import { state } from '../store'
</script>

<template>
  <div class="toasts" aria-live="polite">
    <TransitionGroup name="toast">
      <div v-for="t in state.toasts" :key="t.id" class="toast" :class="{ error: t.error, leaving: t.leaving }">
        <span class="toast-ico"><Icon :name="t.error ? 'warn' : 'check'" :size="15" :stroke="2" /></span>
        <span class="toast-text">{{ t.message }}</span>
      </div>
    </TransitionGroup>
  </div>
</template>

<style scoped>
.toasts {
  position: absolute; left: 50%; bottom: 26px; transform: translateX(-50%);
  display: flex; flex-direction: column; align-items: center; gap: 8px; z-index: 60; pointer-events: none;
}
.toast {
  display: flex; align-items: center; gap: 9px; max-width: 640px; padding: 9px 18px 9px 12px; border-radius: 999px;
  font-size: 12.5px; line-height: 1.4; color: #17253F; white-space: nowrap;
  background: rgba(255, 255, 255, .88); border: 1px solid rgba(30, 54, 110, .16);
  backdrop-filter: blur(18px) saturate(150%); -webkit-backdrop-filter: blur(18px) saturate(150%);
  box-shadow: 0 14px 34px rgba(24, 42, 84, .2), inset 0 1px 0 rgba(255, 255, 255, .6);
  transition: opacity .3s ease, transform .3s ease;
}
.toast-ico {
  width: 22px; height: 22px; border-radius: 50%; display: grid; place-items: center; flex: none;
  background: rgba(31, 174, 152, .16); color: #0A8574;
}
.toast.error { border-color: rgba(232, 88, 120, .42); }
.toast.error .toast-ico { background: rgba(232, 88, 120, .14); color: #C72B47; }
.toast.leaving { opacity: 0; transform: translateY(8px) scale(.96); }
.toast-enter-from { opacity: 0; transform: translateY(14px) scale(.94); }
.toast-enter-active, .toast-leave-active { transition: opacity .28s ease, transform .32s cubic-bezier(.2, 1.3, .4, 1); }
.toast-leave-active { position: absolute; }
.toast-move { transition: transform .3s ease; }
.toast-text { overflow: hidden; text-overflow: ellipsis; }
</style>
