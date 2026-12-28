<script setup>
import { computed, onActivated, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { GlassCard, GlassButton, GlassButtonGroup } from '@thegw/liquidglass-vue'
import Icon from '../components/Icon.vue'
import {
  state, scanDisk, cancelDisk, cleanDisk, selectDiskCategory, toggleDiskCat, toggleDiskItem,
  selectAllDisk, loadDiskItems, openDiskPath
} from '../store'
import { fmtBytes, fmtWhen, fmtSeconds } from '../format'

const dialog = ref('') // '' | 'confirm' | 'progress' | 'result'

const scanning = computed(() => state.disk.scanning)
const cleaning = computed(() => state.disk.cleaning)
const busy = computed(() => scanning.value || cleaning.value)
const cats = computed(() => state.disk.cats || [])
const drives = computed(() => state.disk.drives || [])
const selCat = computed(() => cats.value.find((c) => c.id === state.diskSel) || null)
const items = computed(() => (state.diskItems.catId === state.diskSel ? state.diskItems.items : []))
const itemTotal = computed(() => (state.diskItems.catId === state.diskSel ? state.diskItems.total : 0))

const scanPct = computed(() => {
  const p = state.diskProg
  if (!p || p.phase !== 'scan' || !p.total) return 0
  return Math.min(100, Math.round((p.step / p.total) * 100))
})
const scanFound = computed(() => {
  const p = state.diskProg
  return p && p.phase === 'scan' ? Number(p.foundBytes) || 0 : 0
})
const cleanPct = computed(() => {
  if (!state.disk.cleanTotal) return 0
  return Math.min(100, Math.round((state.disk.cleanStep / state.disk.cleanTotal) * 100))
})

const foundText = computed(() => {
  if (scanning.value) return fmtBytes(scanFound.value, 1)
  if (!state.disk.hasScanned) return '—'
  return fmtBytes(state.disk.foundBytes, 1)
})
const foundSub = computed(() => {
  if (scanning.value) {
    const p = state.diskProg
    return '正在扫描 ' + Math.min((p ? p.step : 0) + 1, state.disk.scanTotal || 0) + ' / ' + (state.disk.scanTotal || 0) + (p && p.name ? ' · ' + p.name : '')
  }
  if (!state.disk.hasScanned) return '点击右侧「开始扫描」'
  return '共 ' + state.disk.foundCount + ' 项 · ' + cats.value.length + ' 个类别'
})

function drivePct(d) {
  return Math.min(100, Math.max(0, Math.round((Number(d.ratio) || 0) * 100))) + '%'
}

function catState(c) {
  if (c.scanning) return '正在扫描…'
  if (!c.scanCompleted) return '等待扫描'
  return c.totalCount + ' 项'
}

function checkClass(v) {
  return v === 1 ? 'all' : v === 2 ? 'some' : ''
}

function onScan() {
  if (busy.value) return
  dialog.value = ''
  scanDisk()
}

function pick(c) {
  if (busy.value || !c.scanCompleted) return
  selectDiskCategory(c.id)
}

function onToggleCat(c) {
  if (busy.value || !c.scanCompleted) return
  toggleDiskCat(c.id, c.checkState !== 1)
}

const sortOptions = [
  { value: 'size', label: '最大优先' },
  { value: 'date', label: '最近修改' },
  { value: 'name', label: '名称' },
]

function onSort(s) {
  if (busy.value || !state.diskSel) return
  if (s !== 'size' && s !== 'date' && s !== 'name') return
  loadDiskItems(state.diskSel, s)
}

function onToggleItem(it) {
  if (busy.value || !state.diskSel) return
  toggleDiskItem(state.diskSel, it.i, !it.sel)
}

function locate(it) {
  openDiskPath(it.virtual ? 'shell:RecycleBinFolder' : it.path)
}

function openConfirm() {
  if (busy.value || !state.disk.selectedCount) return
  dialog.value = 'confirm'
}

function confirmClean() {
  dialog.value = 'progress'
  cleanDisk().then((r) => {
    if (r) dialog.value = 'result'
    else dialog.value = ''
  })
}

function onCancelClean() {
  cancelDisk()
}

const prog = computed(() => {
  const p = state.diskProg
  const phase = p ? p.phase : 'scan'
  return {
    phase,
    step: phase === 'clean' ? state.disk.cleanStep : state.disk.scanStep,
    total: phase === 'clean' ? state.disk.cleanTotal : state.disk.scanTotal,
    name: phase === 'clean' ? state.disk.cleanName : state.disk.scanName
  }
})

// Summary shown in the confirmation and the result dialogs.
const confirmInfo = computed(() => {
  const sel = cats.value.filter((c) => c.selectedCount > 0)
  const recycle = sel.find((c) => c.isRecycleBin) || null
  const needConfirm = sel.filter((c) => c.risk === 'confirm')
  const caution = sel.filter((c) => c.risk === 'caution')
  return {
    count: state.disk.selectedCount,
    bytes: state.disk.selectedBytes,
    catCount: sel.length,
    recycle,
    needConfirm,
    caution,
    cautionNames: caution.map((c) => c.name).join('、')
  }
})

const res = computed(() => state.disk.lastClean || { deleted: 0, skipped: 0, freed: 0, emptiedRecycleBin: false, seconds: 0, errors: [] })
const resErrors = computed(() => (Array.isArray(res.value.errors) ? res.value.errors : []))

// Pick a category to preview as soon as a scan finishes.
function ensureSelection() {
  if (!state.disk.hasScanned || state.disk.scanning || state.disk.cleaning) return
  if (state.diskSel && cats.value.some((c) => c.id === state.diskSel)) return
  if (state.diskSel && state.diskItems.catId === state.diskSel) return
  const first = cats.value.find((c) => c.scanCompleted && c.totalCount > 0) || cats.value.find((c) => c.scanCompleted) || null
  if (first) selectDiskCategory(first.id)
}
watch(() => [state.disk.hasScanned, state.disk.scanning, state.disk.cats.length], ensureSelection)

onActivated(() => {
  // First visit in this session: scan right away. Later visits reuse the scan result.
  if (!state.disk.cats.length && !state.disk.scanning && !state.disk.cleaning) scanDisk()
  else if (state.disk.hasScanned) {
    ensureSelection()
    if (state.diskSel && state.diskItems.catId !== state.diskSel) loadDiskItems(state.diskSel, state.diskSort)
  }
})

function onKey(e) {
  if (e.key !== 'Escape' || !dialog.value) return
  if (dialog.value === 'progress') return
  dialog.value = ''
}
onMounted(() => window.addEventListener('keydown', onKey))
onBeforeUnmount(() => window.removeEventListener('keydown', onKey))
</script>

<template>
  <div class="page disk-page">
    <!-- ======================= top: drives + totals + actions ======================= -->
    <GlassCard class="p-card top" surface="hybrid" :tint="0.3">
      <div class="top-left">
        <div class="p-head">
          <span class="p-title"><Icon name="disk" :size="16" />磁盘空间</span>
          <span class="p-note">固定磁盘 · 只读取容量，不会写入任何内容</span>
        </div>
        <div class="drives">
          <div v-for="d in drives" :key="d.name" class="drive">
            <span class="drive-name">{{ d.name }}</span>
            <span class="drive-label">{{ d.label || d.fs || '本地磁盘' }}</span>
            <span class="drive-bar" :class="{ high: d.ratio >= 0.85 }"><i :style="{ width: drivePct(d) }"></i></span>
            <span class="drive-txt">已用 {{ fmtBytes(d.used, 0) }} / {{ fmtBytes(d.total, 0) }} · 可用 {{ fmtBytes(d.free, 0) }}</span>
          </div>
          <div v-if="!drives.length" class="drive-empty">
            <Icon name="disk" :size="15" />开始扫描后，这里会显示系统盘与固定磁盘的容量。
          </div>
        </div>
      </div>

      <div class="top-stats">
        <div class="stat">
          <div class="stat-cap">发现可清理</div>
          <div class="stat-val">{{ foundText }}</div>
          <div class="stat-sub">{{ foundSub }}</div>
        </div>
        <div class="stat">
          <div class="stat-cap">已勾选</div>
          <div class="stat-val sel">{{ fmtBytes(state.disk.selectedBytes, 1) }}</div>
          <div class="stat-sub">{{ state.disk.selectedCount }} 项 · 清理前可随时调整</div>
        </div>
      </div>

      <div class="top-act">
        <GlassButton class="scan-btn" size="md" surface="liquid" icon-position="start" :disabled="busy" @click="onScan">
          <template #icon><Icon name="refresh" :size="15" :stroke="2" /></template>
          {{ scanning ? '扫描中…' : (state.disk.hasScanned ? '重新扫描' : '开始扫描') }}
        </GlassButton>
        <GlassButton class="clean-btn" size="sm" surface="liquid" icon-position="start" :disabled="busy || !state.disk.selectedCount" @click="openConfirm">
          <template #icon><Icon name="broom" :size="14" :stroke="1.9" /></template>
          清理所选 ({{ state.disk.selectedCount }})
        </GlassButton>
      </div>

      <div v-if="scanning" class="top-progress" :style="{ width: scanPct + '%' }"></div>
    </GlassCard>

    <!-- ======================= body: categories + file preview ======================= -->
    <div class="body">
      <GlassCard class="p-card cats" surface="hybrid" :tint="0.28">
        <div class="p-head">
          <span class="p-title"><Icon name="folder" :size="16" />清理类别</span>
          <span class="p-note">{{ state.disk.hasScanned ? '点击类别可预览文件' : '扫描后按类别列出' }}</span>
        </div>

        <div class="cat-tools">
          <GlassButton class="mini-btn" size="sm" surface="frosted" :tint="0.1" :disabled="busy || !state.disk.hasScanned" @click="selectAllDisk('default')">默认勾选</GlassButton>
          <GlassButton class="mini-btn" size="sm" surface="frosted" :tint="0.1" :disabled="busy || !state.disk.hasScanned" @click="selectAllDisk('all')">全选</GlassButton>
          <GlassButton class="mini-btn" size="sm" surface="frosted" :tint="0.1" :disabled="busy || !state.disk.hasScanned" @click="selectAllDisk('none')">全不选</GlassButton>
          <span class="cat-tools-note">回收站与旧安装包默认不勾选</span>
        </div>

        <div v-if="cats.length" class="cat-list scroll-y">
          <div v-for="c in cats" :key="c.id" class="cat-row" :class="{ active: c.id === state.diskSel, dim: !c.scanCompleted, admin: c.requiresAdmin }"
               @click="pick(c)">
            <GlassButton class="cbox" :class="checkClass(c.checkState)" size="sm" surface="frosted" :tint="0.08" :disabled="busy || !c.scanCompleted"
                         :aria-label="'勾选 ' + c.name" @click.stop="onToggleCat(c)">
              <template #icon>
                <!-- one instance for both states so morphicons morphs check <-> minus instead of swapping nodes -->
                <Icon v-if="c.checkState >= 1" :name="c.checkState === 2 ? 'minus' : 'check'" :morph-key="'cat:' + c.id" :size="11" :stroke="2.8" />
              </template>
            </GlassButton>
            <div class="cat-txt">
              <div class="cat-name">
                <span class="cat-title">{{ c.name }}</span>
                <span v-if="c.requiresAdmin" class="cat-lock" title="需要管理员权限"><Icon name="lock" :size="9" :stroke="2.2" />管理员</span>
                <span class="risk" :class="c.risk">{{ c.riskLabel }}</span>
              </div>
              <div class="cat-desc">{{ c.desc }}</div>
            </div>
            <div class="cat-num">
              <b>{{ c.scanCompleted ? fmtBytes(c.totalBytes, 1) : (c.scanning ? '…' : '—') }}</b>
              <span>{{ catState(c) }}</span>
            </div>
          </div>
        </div>

        <div v-else-if="scanning" class="panel-empty">
          <div class="pe-ico"><Icon name="refresh" :size="22" :class="{ spinning: scanning }" /></div>
          <div class="pe-title">正在扫描可以清理的内容…</div>
          <div class="pe-sub">{{ prog.name || '正在准备扫描' }} · 第 {{ Math.min(prog.step + 1, state.disk.scanTotal || 1) }} / {{ state.disk.scanTotal || '…' }} 个类别</div>
          <div class="pe-bar"><i :style="{ width: scanPct + '%' }"></i></div>
        </div>
        <div v-else class="panel-empty">
          <div class="pe-ico"><Icon name="folder" :size="22" /></div>
          <div class="pe-title">还没有扫描结果</div>
          <div class="pe-sub">点击右上角「开始扫描」，按类别查看可以清理的临时文件与缓存。</div>
        </div>
      </GlassCard>

      <GlassCard class="p-card items" surface="hybrid" :tint="0.28">
        <div class="p-head">
          <span class="p-title"><Icon name="eye" :size="16" />{{ selCat ? selCat.name : '文件预览' }}</span>
          <GlassButtonGroup
            v-if="selCat"
            class="sort"
            :class="{ 'on-size': state.diskSort === 'size', 'on-date': state.diskSort === 'date', 'on-name': state.diskSort === 'name' }"
            size="sm"
            surface="frosted"
            :tint="0.08"
            label="文件排序方式"
            :options="sortOptions"
            :disabled="busy"
            @select="onSort"
          />
        </div>

        <template v-if="selCat">
          <div class="items-sub">
            <span class="sub-desc">{{ selCat.desc }}</span>
            <span class="sub-tags">
              <span v-if="selCat.requiresAdmin" class="sub-tag admin"><Icon name="lock" :size="9" :stroke="2.2" />需要管理员权限</span>
              <span class="sub-tag">已勾选 {{ selCat.selectedCount }} / {{ selCat.totalCount }} 项 · {{ fmtBytes(selCat.selectedBytes, 1) }}</span>
            </span>
          </div>

          <div v-if="items.length" class="item-list scroll-y">
            <div v-for="it in items" :key="it.i" class="item-row" :class="{ on: it.sel }">
              <!-- Per-row controls are plain buttons with a CSS glass finish: 300 rows would
                   otherwise create 600 live WebGL canvases and stall every page switch. -->
              <button type="button" class="cbox sm lite" :class="{ all: it.sel }" :disabled="busy" :aria-label="'勾选 ' + it.name" @click="onToggleItem(it)">
                <Icon v-if="it.sel" name="check" :size="10" :stroke="2.8" />
              </button>
              <span class="item-ext" :class="{ virt: it.virtual }">{{ it.virtual ? '回收' : (it.ext || '文件').replace('.', '').slice(0, 4).toUpperCase() }}</span>
              <div class="item-main">
                <div class="item-name" :title="it.name">{{ it.name }}</div>
                <div class="item-hint" :title="it.hint">{{ it.virtual ? '清空后无法恢复，请先确认回收站里没有要找回的文件' : it.hint }}</div>
              </div>
              <span class="item-size">{{ fmtBytes(it.size, 1) }}</span>
              <span class="item-date">{{ fmtWhen(it.date) }}</span>
              <button type="button" class="item-open lite" title="在资源管理器中显示" aria-label="在资源管理器中显示" @click="locate(it)">
                <Icon name="folder" :size="14" />
              </button>
            </div>
          </div>
          <div v-else-if="state.diskItems.loading" class="panel-empty">
            <div class="pe-ico"><Icon name="refresh" :size="22" /></div>
            <div class="pe-title">正在读取文件列表…</div>
          </div>
          <div v-else class="panel-empty">
            <div class="pe-ico"><Icon name="check" :size="22" /></div>
            <div class="pe-title">{{ selCat.isRecycleBin ? '回收站是空的' : '这个类别里没有可清理的文件' }}</div>
            <div class="pe-sub">{{ selCat.isRecycleBin ? '没有需要清空的已删除文件。' : '很干净，不需要清理。' }}</div>
          </div>

          <div class="items-foot">
            <span v-if="itemTotal > items.length">仅显示占用最大的前 {{ items.length }} 项，共 {{ itemTotal }} 项；勾选与清理作用于整个类别。</span>
            <span v-else>共 {{ itemTotal }} 项 · 本页显示全部</span>
            <span class="foot-right">清理前不会删除任何文件</span>
          </div>
        </template>

        <div v-else-if="scanning" class="panel-empty">
          <div class="pe-ico"><Icon name="eye" :size="22" /></div>
          <div class="pe-title">扫描完成后可在这里预览文件</div>
          <div class="pe-sub">每个类别最多列出占用最大的 300 项，勾选后可逐项调整。</div>
        </div>
        <div v-else class="panel-empty">
          <div class="pe-ico"><Icon name="eye" :size="22" /></div>
          <div class="pe-title">选择一个类别预览文件</div>
          <div class="pe-sub">左侧点击任意类别，这里会列出占用最大的文件与所在位置。</div>
        </div>
      </GlassCard>
    </div>

    <!-- ======================= confirm / progress / result dialog ======================= -->
    <div v-if="dialog" class="mask">
      <!-- confirm -->
      <div v-if="dialog === 'confirm'" class="dlg" role="dialog" aria-modal="true" aria-label="确认清理">
        <div class="dlg-head">
          <span class="dlg-ico warn"><Icon name="warn" :size="18" /></span>
          <div class="dlg-head-txt">
            <div class="dlg-title">确认清理所选内容？</div>
            <div class="dlg-sub">已勾选的临时文件与缓存会被直接删除，删除后无法恢复；回收站会被清空。</div>
          </div>
        </div>
        <div class="dlg-big">
          <b>{{ fmtBytes(confirmInfo.bytes, 1) }}</b>
          <span>{{ confirmInfo.count }} 项 · 涉及 {{ confirmInfo.catCount }} 个类别</span>
        </div>
        <div class="dlg-list scroll-y">
          <div v-if="confirmInfo.recycle" class="dlg-row danger">
            <Icon name="warn" :size="14" />
            <span>将清空回收站：{{ confirmInfo.recycle.selectedCount }} 项（{{ fmtBytes(confirmInfo.recycle.selectedBytes, 1) }}），清空后无法找回。</span>
          </div>
          <div v-for="c in confirmInfo.needConfirm" :key="c.id" class="dlg-row danger">
            <Icon name="warn" :size="14" />
            <span>需确认类别「{{ c.name }}」：{{ c.selectedCount }} 项（{{ fmtBytes(c.selectedBytes, 1) }}），请确认其中没有还需要的内容。</span>
          </div>
          <div v-if="confirmInfo.caution.length" class="dlg-row note">
            <Icon name="sparkle" :size="14" />
            <span>注意类别 {{ confirmInfo.caution.length }} 个（{{ confirmInfo.cautionNames }}）：清理后首次打开浏览器、游戏或资源管理器会稍慢，缓存会自动重建。</span>
          </div>
          <div v-if="!confirmInfo.recycle && !confirmInfo.needConfirm.length && !confirmInfo.caution.length" class="dlg-row ok">
            <Icon name="check" :size="14" :stroke="2.2" />
            <span>所选内容全部为可安全清理的临时文件与缓存。</span>
          </div>
        </div>
        <div class="dlg-act">
          <GlassButton class="btn-ghost" size="sm" surface="frosted" :tint="0.12" @click="dialog = ''">取消</GlassButton>
          <GlassButton class="btn-main" size="sm" surface="liquid" icon-position="start" @click="confirmClean">
            <template #icon><Icon name="broom" :size="15" :stroke="1.9" /></template>确认清理
          </GlassButton>
        </div>
      </div>

      <!-- progress -->
      <div v-else-if="dialog === 'progress'" class="dlg" role="dialog" aria-modal="true" aria-label="正在清理">
        <div class="dlg-head">
          <span class="dlg-ico"><Icon name="broom" :size="18" /></span>
          <div class="dlg-head-txt">
            <div class="dlg-title">正在清理所选内容…</div>
            <div class="dlg-sub">已处理 {{ prog.step }} / {{ prog.total }} 项{{ prog.name ? ' · ' + prog.name : '' }}</div>
          </div>
        </div>
        <div class="dlg-bar"><i :style="{ width: cleanPct + '%' }"></i></div>
        <div class="dlg-hint">清理过程中可以随时取消；已经删除的文件不会恢复。</div>
        <div class="dlg-act">
          <GlassButton class="btn-ghost" size="sm" surface="frosted" :tint="0.12" @click="onCancelClean">取消清理</GlassButton>
        </div>
      </div>

      <!-- result -->
      <div v-else class="dlg" role="dialog" aria-modal="true" aria-label="清理结果">
        <div class="dlg-head">
          <span class="dlg-ico" :class="resErrors.length ? 'warn' : 'ok'"><Icon :name="resErrors.length ? 'warn' : 'check'" :size="18" :stroke="2.2" /></span>
          <div class="dlg-head-txt">
            <div class="dlg-title">{{ resErrors.length && !res.deleted ? '清理未能完成' : '清理完成' }}</div>
            <div class="dlg-sub">{{ resErrors.length ? '部分内容未能删除，详情见下方。' : '所选内容已处理完毕，未勾选的文件保持原样。' }}</div>
          </div>
        </div>
        <div class="dlg-big">
          <b>{{ fmtBytes(res.freed, 1) }}</b>
          <span>实际释放的空间</span>
        </div>
        <div class="res-grid">
          <div><b>{{ res.deleted }}</b><span>已删除（项）</span></div>
          <div><b>{{ res.skipped }}</b><span>已跳过（项）</span></div>
          <div><b>{{ fmtSeconds(res.seconds) }}</b><span>耗时</span></div>
          <div><b>{{ res.emptiedRecycleBin ? '已清空' : '保持不变' }}</b><span>回收站</span></div>
        </div>
        <div v-if="resErrors.length" class="dlg-errs scroll-y">
          <div v-for="(e, i) in resErrors" :key="i" class="dlg-err">{{ e }}</div>
        </div>
        <div class="dlg-act">
          <GlassButton class="btn-main" size="sm" surface="liquid" @click="dialog = ''">完成</GlassButton>
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.disk-page { height: 100%; }

/* ---------------- top ---------------- */
.top { flex: none; height: 132px; padding: 14px 20px 14px; display: flex; align-items: stretch; gap: 16px; position: relative; overflow: hidden; }
.top-left { flex: 1; min-width: 0; display: flex; flex-direction: column; gap: 7px; }
.drives { flex: 1; min-height: 0; display: flex; flex-direction: column; justify-content: center; gap: 7px; }
.drive { display: flex; align-items: center; gap: 9px; height: 22px; font-size: 11.5px; white-space: nowrap; }
.drive-name { width: 30px; flex: none; font-size: 13px; font-weight: 700; color: #14213A; }
.drive-label { width: 64px; flex: none; overflow: hidden; text-overflow: ellipsis; color: rgba(28, 44, 80, .68); }
.drive-bar { flex: 1; min-width: 40px; height: 6px; border-radius: 3px; background: rgba(30, 54, 110, .13); overflow: hidden; }
.drive-bar i { display: block; height: 100%; border-radius: 3px; background: linear-gradient(90deg, #4C82F0, #1FAE98); box-shadow: 0 0 8px rgba(31, 174, 152, .35); }
.drive-bar.high i { background: linear-gradient(90deg, #D9A23C, #F07A62); box-shadow: 0 0 8px rgba(240, 122, 98, .3); }
.drive-txt { flex: none; color: rgba(28, 44, 80, .7); font-variant-numeric: tabular-nums; font-size: 11px; }
.drive-empty { display: flex; align-items: center; gap: 7px; font-size: 11.5px; color: rgba(28, 44, 80, .66); }

.top-stats { flex: none; display: flex; align-items: center; gap: 18px; padding-left: 18px; border-left: 1px solid rgba(24, 42, 84, .09); }
.stat { min-width: 96px; display: flex; flex-direction: column; gap: 1px; }
.stat-cap { font-size: 10.5px; letter-spacing: .06em; color: rgba(28, 44, 80, .68); }
.stat-val { font-size: 25px; font-weight: 700; line-height: 1.15; color: #14213A; font-variant-numeric: tabular-nums; letter-spacing: -.01em; white-space: nowrap; }
.stat-val.sel { color: #0A8574; text-shadow: 0 0 18px rgba(31, 174, 152, .3); }
.stat-sub { font-size: 10px; color: rgba(30, 48, 84, .64); white-space: nowrap; max-width: 176px; overflow: hidden; text-overflow: ellipsis; }

.top-act { flex: none; width: 140px; display: flex; flex-direction: column; justify-content: center; gap: 7px; padding-left: 16px; border-left: 1px solid rgba(24, 42, 84, .09); }
.scan-btn { width: 100%; font-weight: 600; }
/* GlassButton shells: the library draws the glass and its press physics; these rules only pin size / ink. */
.clean-btn {
  height: 33px; min-height: 33px; width: 100%; padding: 0 10px; border-radius: 12px; flex: none; gap: 5px;
  font-size: 11.5px; font-weight: 600; line-height: 1; color: #14213A;
  box-shadow: 0 0 16px rgba(31, 174, 152, .16);
}
.clean-btn:hover:not(:disabled) { color: #0E1A30; box-shadow: 0 0 20px rgba(31, 174, 152, .3); }
.clean-btn:active:not(:disabled) { transform: scale(.97); }
.clean-btn:disabled { box-shadow: none; }
.top-progress { position: absolute; left: 0; bottom: 0; height: 3px; background: linear-gradient(90deg, #4C82F0, #1FAE98); box-shadow: 0 0 10px rgba(31, 174, 152, .4); }

/* ---------------- body ---------------- */
.body { flex: 1; min-height: 0; display: flex; gap: 14px; }
.cats { flex: none; width: 376px; padding: 16px 14px 12px 16px; display: flex; flex-direction: column; min-height: 0; }
.items { flex: 1; min-width: 0; padding: 16px 16px 12px 18px; display: flex; flex-direction: column; min-height: 0; }

.cat-tools { flex: none; display: flex; align-items: center; gap: 6px; margin-top: 9px; }
.mini-btn {
  height: 24px; min-height: 24px; padding: 0 9px; border-radius: 8px; flex: none; gap: 0; white-space: nowrap;
  font-size: 10.5px; font-weight: 600; line-height: 1; color: rgba(22, 38, 72, .86);
}
.mini-btn:hover:not(:disabled) { color: #0E1A30; }
.mini-btn:active:not(:disabled) { transform: scale(.96); }
.cat-tools-note { margin-left: auto; font-size: 9.5px; color: rgba(30, 48, 84, .58); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }

.cat-list { flex: 1; min-height: 0; margin-top: 8px; padding-right: 5px; display: flex; flex-direction: column; gap: 4px; }
.cat-row {
  flex: none; display: flex; align-items: center; gap: 9px; min-height: 44px; padding: 5px 8px 5px 8px; border-radius: 13px; cursor: pointer;
  border: 1px solid transparent; background: rgba(24, 42, 84, .045);
  transition: background .18s ease, border-color .18s ease;
}
.cat-row:hover { background: rgba(24, 42, 84, .085); }
.cat-row.active { background: rgba(31, 174, 152, .11); border-color: rgba(31, 174, 152, .38); box-shadow: inset 0 1px 0 rgba(24, 42, 84, .075); }
.cat-row.dim { cursor: default; opacity: .62; }
.cat-row.dim:hover { background: rgba(24, 42, 84, .045); }

/* Checkboxes are GlassButtons: the library draws the glass shell and its press physics; these
   rules only pin the tiny footprint and the checked tint. */
.cbox {
  width: 18px; height: 18px; min-width: 18px; min-height: 18px; flex: none; padding: 0; gap: 0; border-radius: 6px;
  display: grid; place-items: center; cursor: pointer; color: #0B5A4F; font-size: 0; line-height: 0;
  transition: background .16s ease, border-color .16s ease, transform .14s ease;
}
.cbox :deep(svg) { width: 11px; height: 11px; }
.cbox.sm { width: 16px; height: 16px; min-width: 16px; min-height: 16px; border-radius: 5px; }
.cbox.sm :deep(svg) { width: 10px; height: 10px; }
.cbox:hover:not(:disabled) { border-color: rgba(31, 174, 152, .85); }
.cbox:active:not(:disabled) { transform: scale(.9); }
.cbox.all { background: linear-gradient(135deg, #9BF0E0, #6FD9C6) !important; border-color: rgba(82, 214, 193, .9) !important; box-shadow: 0 0 10px rgba(31, 174, 152, .3) !important; color: #071c22 !important; }
.app:not(.live) .cbox.all :deep(canvas) { opacity: .25 !important; }
.cbox.some { border-color: #1FAE98 !important; background: rgba(31, 174, 152, .22) !important; color: #0A8574 !important; }
.cbox:disabled { cursor: default; opacity: .55; }
/* Row-level checkboxes are native buttons, so they carry their own small glass finish. */
.cbox.lite, .item-open.lite {
  background: linear-gradient(145deg, rgba(255, 255, 255, .82), rgba(234, 242, 255, .5) 55%, rgba(219, 232, 255, .4));
  border: 1px solid rgba(255, 255, 255, .88);
  box-shadow: 0 2px 6px rgba(24, 42, 84, .1), inset 0 1px 0 rgba(255, 255, 255, .92);
  backdrop-filter: blur(6px) saturate(140%); -webkit-backdrop-filter: blur(6px) saturate(140%);
}
.cbox.lite:hover:not(:disabled) { border-color: rgba(31, 174, 152, .85); box-shadow: 0 2px 8px rgba(31, 174, 152, .22), inset 0 1px 0 rgba(255, 255, 255, .92); }
.cbox.lite:focus-visible, .item-open.lite:focus-visible { outline: 2px solid rgba(31, 174, 152, .55); outline-offset: 1px; }

.cat-txt { flex: 1; min-width: 0; display: flex; flex-direction: column; gap: 2px; }
.cat-name { display: flex; align-items: center; gap: 5px; min-width: 0; }
.cat-title { font-size: 12.5px; font-weight: 600; color: #14213A; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.cat-lock { display: inline-flex; align-items: center; gap: 2px; flex: none; font-size: 9px; font-weight: 600; color: #96670A; padding: 1px 4px; border-radius: 5px; background: rgba(210, 152, 44, .11); border: 1px solid rgba(210, 152, 44, .32); white-space: nowrap; }
.risk { flex: none; font-size: 9px; font-weight: 700; line-height: 1; padding: 3px 5px; border-radius: 6px; white-space: nowrap; letter-spacing: .02em; }
.risk.safe { color: #0A8574; background: rgba(31, 174, 152, .12); border: 1px solid rgba(31, 174, 152, .3); }
.risk.caution { color: #8A5E06; background: rgba(210, 152, 44, .13); border: 1px solid rgba(210, 152, 44, .36); }
.risk.confirm { color: #C72B47; background: rgba(224, 69, 92, .13); border: 1px solid rgba(224, 69, 92, .36); }
.cat-desc { font-size: 10px; color: rgba(30, 48, 84, .62); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.cat-num { flex: none; width: 82px; display: flex; flex-direction: column; align-items: flex-end; gap: 2px; white-space: nowrap; }
.cat-num b { font-size: 12px; font-weight: 600; color: #17253F; font-variant-numeric: tabular-nums; }
.cat-num span { font-size: 9.5px; color: rgba(30, 48, 84, .62); font-variant-numeric: tabular-nums; }
.cat-row.active .cat-num b { color: #0A8574; }

/* ---------------- items panel ---------------- */
/* Sort control is the official GlassButtonGroup; give its glass pill room inside the panel header. */
.items .p-head { height: auto; min-height: 36px; }
/* Selected option: finish only (colour and inner tint), never size, padding or radius. */
.sort.on-size :deep(button:nth-of-type(1)),
.sort.on-date :deep(button:nth-of-type(2)),
.sort.on-name :deep(button:nth-of-type(3)) {
  color: #0A6B5F;
  background: linear-gradient(145deg, rgba(255, 255, 255, .78), rgba(190, 240, 230, .62));
  box-shadow: inset 0 0 0 1px rgba(64, 190, 168, .55), 0 1px 4px rgba(31, 174, 152, .18);
}

.items-sub { flex: none; display: flex; flex-direction: column; gap: 5px; margin-top: 8px; }
.sub-desc { font-size: 10.5px; color: rgba(28, 44, 80, .68); line-height: 1.45; display: -webkit-box; -webkit-line-clamp: 2; -webkit-box-orient: vertical; overflow: hidden; min-height: 30px; }
.sub-tags { display: flex; align-items: center; gap: 6px; flex-wrap: wrap; }
.sub-tag { display: inline-flex; align-items: center; gap: 3px; font-size: 10px; font-weight: 600; color: rgba(22, 38, 72, .8); padding: 3px 8px; border-radius: 999px; background: rgba(24, 42, 84, .06); border: 1px solid rgba(24, 42, 84, .1); white-space: nowrap; font-variant-numeric: tabular-nums; }
.sub-tag.admin { color: #96670A; background: rgba(210, 152, 44, .11); border-color: rgba(210, 152, 44, .3); }

.item-list { flex: 1; min-height: 0; margin-top: 8px; padding-right: 4px; display: flex; flex-direction: column; gap: 2px; }
.item-row { flex: none; display: flex; align-items: center; gap: 8px; height: 38px; padding: 0 6px 0 7px; border-radius: 10px; border: 1px solid transparent; white-space: nowrap; }
.item-row:hover { background: rgba(24, 42, 84, .06); }
.item-row.on { background: rgba(31, 174, 152, .08); }
.item-ext {
  width: 34px; height: 20px; flex: none; display: grid; place-items: center; border-radius: 6px; font-size: 8.5px; font-weight: 700; letter-spacing: .03em;
  color: #2B4FAE; background: rgba(76, 116, 226, .1); border: 1px solid rgba(76, 116, 226, .22); overflow: hidden;
}
.item-ext.virt { color: #8A5E06; background: rgba(210, 152, 44, .13); border-color: rgba(210, 152, 44, .3); }
.item-main { flex: 1; min-width: 0; display: flex; flex-direction: column; gap: 1px; }
.item-name { font-size: 11.5px; font-weight: 600; color: #17253F; overflow: hidden; text-overflow: ellipsis; }
.item-hint { font-size: 9.5px; color: rgba(30, 48, 84, .6); overflow: hidden; text-overflow: ellipsis; }
.item-size { flex: none; width: 62px; text-align: right; font-size: 11px; font-weight: 600; color: #2A3C5E; font-variant-numeric: tabular-nums; }
.item-date { flex: none; width: 74px; text-align: right; font-size: 10px; color: rgba(150, 168, 208, .82); font-variant-numeric: tabular-nums; }
.item-open {
  width: 24px; height: 24px; min-width: 24px; min-height: 24px; flex: none; padding: 0; gap: 0; border-radius: 8px;
  display: grid; place-items: center; cursor: pointer; color: rgba(28, 44, 80, .8); font-size: 0; line-height: 0;
  transition: color .16s ease, transform .14s ease;
}
.item-open :deep(svg) { width: 14px; height: 14px; }
.item-open:hover:not(:disabled) { color: #0A8574; border-color: rgba(31, 174, 152, .7); }
.item-open:active:not(:disabled) { transform: scale(.92); }

.items-foot { flex: none; display: flex; align-items: center; justify-content: space-between; gap: 10px; margin-top: 6px; padding-top: 8px; border-top: 1px solid rgba(24, 42, 84, .085); font-size: 10px; color: rgba(30, 48, 84, .62); white-space: nowrap; }
.items-foot > span:first-child { overflow: hidden; text-overflow: ellipsis; }
.foot-right { flex: none; color: rgba(143, 235, 217, .82); }

/* ---------------- empty states ---------------- */
.panel-empty { flex: 1; min-height: 0; display: flex; flex-direction: column; align-items: center; justify-content: center; text-align: center; gap: 6px; padding: 0 24px; }
.pe-ico { width: 48px; height: 48px; border-radius: 16px; display: grid; place-items: center; color: rgba(44, 99, 214, .9); background: rgba(31, 174, 152, .09); border: 1px solid rgba(31, 174, 152, .22); margin-bottom: 3px; }
.pe-title { font-size: 13px; font-weight: 600; color: rgba(20, 33, 58, .86); }
.pe-sub { font-size: 11px; color: rgba(30, 48, 84, .64); line-height: 1.55; max-width: 360px; overflow: hidden; text-overflow: ellipsis; }
.pe-bar { width: 220px; height: 4px; margin-top: 8px; border-radius: 2px; background: rgba(30, 54, 110, .13); overflow: hidden; }
.pe-bar i { display: block; height: 100%; border-radius: 2px; background: linear-gradient(90deg, #4C82F0, #1FAE98); }
.spinning { animation: spin 1s linear infinite; }
@keyframes spin { to { transform: rotate(360deg); } }

/* ---------------- dialog ---------------- */
.mask {
  position: absolute; inset: 0; z-index: 20; display: grid; place-items: center; border-radius: 24px;
  background: rgba(20, 34, 64, .28); backdrop-filter: blur(3px); -webkit-backdrop-filter: blur(3px);
  animation: maskIn .18s ease both;
}
@keyframes maskIn { 0% { opacity: 0; } 100% { opacity: 1; } }
.dlg {
  width: 486px; max-height: 100%; padding: 20px 22px 18px; border-radius: 24px; display: flex; flex-direction: column; gap: 12px;
  background: linear-gradient(180deg, rgba(252, 253, 255, .97), rgba(238, 243, 252, .97));
  border: 1px solid rgba(24, 42, 84, .14); box-shadow: 0 26px 70px rgba(24, 42, 84, .28), inset 0 1px 0 rgba(255, 255, 255, .85);
  animation: dlgIn .22s cubic-bezier(.2, .9, .3, 1.05) both;
}
@keyframes dlgIn { 0% { opacity: 0; transform: translateY(10px) scale(.97); } 100% { opacity: 1; transform: none; } }
.dlg-head { display: flex; align-items: flex-start; gap: 11px; }
.dlg-ico { width: 38px; height: 38px; flex: none; border-radius: 13px; display: grid; place-items: center; color: #2B4FAE; background: rgba(76, 116, 226, .11); border: 1px solid rgba(76, 116, 226, .26); }
.dlg-ico.warn { color: #8A5E06; background: rgba(210, 152, 44, .14); border-color: rgba(210, 152, 44, .36); }
.dlg-ico.ok { color: #0A8574; background: rgba(31, 174, 152, .13); border-color: rgba(31, 174, 152, .34); }
.dlg-head-txt { flex: 1; min-width: 0; display: flex; flex-direction: column; gap: 3px; }
.dlg-title { font-size: 15px; font-weight: 700; color: #14213A; }
.dlg-sub { font-size: 11px; line-height: 1.55; color: rgba(28, 44, 80, .7); }
.dlg-big { display: flex; align-items: baseline; gap: 10px; padding: 10px 14px; border-radius: 15px; background: rgba(24, 42, 84, .075); border: 1px solid rgba(24, 42, 84, .075); }
.dlg-big b { font-size: 30px; font-weight: 700; line-height: 1.05; color: #14213A; letter-spacing: -.01em; font-variant-numeric: tabular-nums; text-shadow: 0 0 20px rgba(31, 174, 152, .2); }
.dlg-big span { font-size: 11.5px; color: rgba(28, 44, 80, .7); }
.dlg-list { display: flex; flex-direction: column; gap: 6px; max-height: 190px; padding-right: 2px; }
.dlg-row { display: flex; align-items: flex-start; gap: 7px; padding: 7px 10px; border-radius: 11px; font-size: 11px; line-height: 1.5; }
.dlg-row .ico { margin-top: 2px; }
.dlg-row.danger { color: #A81F3B; background: rgba(224, 69, 92, .09); border: 1px solid rgba(224, 69, 92, .26); }
.dlg-row.note { color: #8A5E06; background: rgba(210, 152, 44, .1); border: 1px solid rgba(210, 152, 44, .26); }
.dlg-row.ok { color: #0A8574; background: rgba(31, 174, 152, .09); border: 1px solid rgba(31, 174, 152, .22); }
.dlg-bar { height: 6px; border-radius: 3px; background: rgba(30, 54, 110, .13); overflow: hidden; margin-top: 4px; }
.dlg-bar i { display: block; height: 100%; border-radius: 3px; background: linear-gradient(90deg, #4C82F0, #1FAE98); box-shadow: 0 0 10px rgba(31, 174, 152, .4); transition: width .3s ease; }
.dlg-hint { font-size: 10.5px; color: rgba(30, 48, 84, .64); }
.dlg-act { display: flex; justify-content: flex-end; gap: 8px; margin-top: 2px; }
.btn-ghost, .btn-main {
  height: 36px; min-height: 36px; padding: 0 18px; border-radius: 13px; flex: none; gap: 6px;
  font-size: 12.5px; font-weight: 600; line-height: 1; white-space: nowrap;
}
.btn-ghost { color: rgba(22, 38, 72, .86); }
.btn-ghost:hover { color: #0E1A30; }
.btn-main { color: #14213A; box-shadow: 0 0 0 1px rgba(47, 184, 164, .35), 0 0 16px rgba(31, 174, 152, .22); }
.btn-main:hover { color: #0E1A30; filter: brightness(1.08); }
.btn-ghost:active, .btn-main:active { transform: scale(.97); }

.res-grid { display: grid; grid-template-columns: repeat(4, 1fr); gap: 8px; }
.res-grid div { display: flex; flex-direction: column; gap: 2px; padding: 8px 10px; border-radius: 12px; background: rgba(24, 42, 84, .06); border: 1px solid rgba(24, 42, 84, .075); min-width: 0; }
.res-grid b { font-size: 13px; font-weight: 600; color: #17253F; font-variant-numeric: tabular-nums; white-space: nowrap; }
.res-grid span { font-size: 9.5px; color: rgba(30, 48, 84, .64); white-space: nowrap; }
.dlg-errs { display: flex; flex-direction: column; gap: 4px; max-height: 96px; padding: 8px 10px; border-radius: 11px; background: rgba(224, 69, 92, .08); border: 1px solid rgba(224, 69, 92, .24); }
.dlg-err { font-size: 10.5px; line-height: 1.45; color: #A81F3B; word-break: break-all; }

@media (prefers-reduced-motion: reduce) {
  .mask, .dlg { animation: none; }
}
</style>
