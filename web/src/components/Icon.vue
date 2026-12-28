<script>
// Module scope (a plain <script> block, not <script setup>) so every instance shares the same
// glyph table and the same "last shown" memory.
import {
  ArrowDownToLine, ArrowRight, BatteryMedium, Broom, Check, Clock, Copy, Cpu, Eye, Fan, Folder, Gauge, Gpu,
  HardDrive, History, Lock, MemoryStick, Minus, Plus, Power, RefreshCw, Rocket, ShieldCheck, SlidersHorizontal,
  Sparkles, TriangleAlert, Wifi, X, Zap
} from 'lucide'

// Last glyph shown per morph key (only icons that opt in with `morph-key`).
const LAST = new Map()
</script>

<script setup>
import { computed, onMounted, ref, watch } from 'vue'
import { MorphIcon } from 'morphicons/vue'

const props = defineProps({
  name: { type: String, required: true },
  size: { type: [Number, String], default: 20 },
  stroke: { type: [Number, String], default: 1.7 },
  spring: { type: [String, Object], default: 'snappy' },
  // Identity for icons rendered through GlassSwap (GlassButton's #icon / default slot). GlassSwap
  // re-keys and re-mounts its slot content whenever it changes, which would turn a morph into an
  // instant swap. With a key, Icon remembers the glyph it last showed for that spot and the
  // freshly mounted instance flies from it to the new glyph.
  morphKey: { type: String, default: '' }
})

// Icons are Lucide IconNode data (all on the same 24x24 grid), rendered by morphicons' MorphIcon.
// The map lives at module scope so every icon keeps a stable reference: when `name` switches
// (bolt <-> refresh, lock <-> shield, check <-> minus ...) the same <svg> morphs between shapes.
const ICONS = {
  memory: MemoryStick,
  disk: HardDrive,
  hardware: Gpu,
  tools: SlidersHorizontal,
  bolt: Zap,
  shield: ShieldCheck,
  lock: Lock,
  clock: Clock,
  power: Power,
  sparkle: Sparkles,
  check: Check,
  warn: TriangleAlert,
  refresh: RefreshCw,
  history: History,
  min: Minus,
  close: X,
  plus: Plus,
  minus: Minus,
  arrow: ArrowRight,
  download: ArrowDownToLine,
  folder: Folder,
  broom: Broom,
  eye: Eye,
  chip: Cpu,
  copy: Copy,
  fan: Fan,
  battery: BatteryMedium,
  wifi: Wifi,
  startup: Rocket,
  gauge: Gauge
}

const prev = props.morphKey ? LAST.get(props.morphKey) : undefined
const fromPrev = prev !== undefined && prev !== props.name && !!ICONS[prev] && !!ICONS[props.name]
const shown = ref(fromPrev ? prev : props.name)

// Unknown names render an empty path (same fallback as before).
const icon = computed(() => ICONS[shown.value] || '')
const svg = ref(null)

function remember() {
  if (props.morphKey && ICONS[props.name]) LAST.set(props.morphKey, props.name)
}

onMounted(() => {
  const target = ICONS[props.name]
  if (fromPrev && target && svg.value) {
    svg.value.morphTo(target, props.spring)
    shown.value = props.name
  }
  remember()
})

watch(() => props.name, (n) => {
  if (shown.value !== n) shown.value = n
  remember()
})
</script>

<template>
  <MorphIcon ref="svg" class="ico" :icon="icon" :size="size" :stroke-width="stroke" :spring="spring" reduced-motion="user" />
</template>

<style scoped>
.ico { display: block; flex: none; }
</style>
